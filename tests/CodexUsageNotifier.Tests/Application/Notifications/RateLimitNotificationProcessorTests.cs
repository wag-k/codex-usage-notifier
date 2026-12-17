using CodexUsageNotifier.Application.Abstractions;
using CodexUsageNotifier.Application.Gmail;
using CodexUsageNotifier.Application.Notifications;
using CodexUsageNotifier.Application.Ntfy;
using CodexUsageNotifier.Application.State;
using CodexUsageNotifier.Domain.Models;
using CodexUsageNotifier.Domain.Services;
using CodexUsageNotifier.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodexUsageNotifier.Tests.Application.Notifications;

/// <summary>
/// Windows通知の保留、送信、および永続化による重複防止を検証します。
/// </summary>
[TestClass]
    public sealed class RateLimitNotificationProcessorTests
{
    /// <summary>
    /// 禁止時間中は通知を送らず07:00まで保留することを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_DuringQuietHours_DefersNotification()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 1, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        MutableTimeProvider timeProvider = new(nowUtc);
        RateLimitNotificationProcessor processor = CreateProcessor(stateStore, sender, timeProvider);
        RateLimitWindow window = CreateFiveHourWindow(nowUtc);
        UsageSnapshot snapshot = CreateSnapshot(window, nowUtc);

        NotificationProcessingResult result = await processor.ProcessAsync(
            snapshot,
            AppSettings.CreateDefault(),
            CancellationToken.None);

        Assert.AreEqual(0, sender.SendCount);
        Assert.AreEqual(new DateTimeOffset(2026, 8, 5, 7, 0, 0, TimeSpan.Zero), result.DeferredUntilUtc);
        RateLimitNotificationState state = result.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(DeliveryStatus.NotAttempted, state.WindowsDeliveryStatus);
        Assert.AreEqual(result.DeferredUntilUtc, state.DeferredUntilUtc);
    }

    /// <summary>
    /// 禁止時間終了後に保留通知を1回送信し、後続取得では重複しないことを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_AfterQuietHours_SendsDeferredNotificationOnce()
    {
        DateTimeOffset quietUtc = new(2026, 8, 5, 1, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        MutableTimeProvider timeProvider = new(quietUtc);
        RateLimitNotificationProcessor processor = CreateProcessor(stateStore, sender, timeProvider);
        RateLimitWindow window = CreateFiveHourWindow(quietUtc);
        await processor.ProcessAsync(
            CreateSnapshot(
                [window, CreateAuxiliaryWeeklyWindow(70)],
                quietUtc),
            AppSettings.CreateDefault(),
            CancellationToken.None);

        DateTimeOffset afterQuietUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        timeProvider.SetUtcNow(afterQuietUtc);
        RateLimitWindow currentWindow = CreateFiveHourWindow(afterQuietUtc);
        NotificationProcessingResult sent = await processor.ProcessAsync(
            CreateSnapshot(
                [currentWindow, CreateAuxiliaryWeeklyWindow(64)],
                afterQuietUtc),
            AppSettings.CreateDefault(),
            CancellationToken.None);
        await processor.ProcessAsync(
            CreateSnapshot(currentWindow, afterQuietUtc.AddMinutes(1)),
            AppSettings.CreateDefault(),
            CancellationToken.None);

        Assert.AreEqual(1, sender.SendCount);
        StringAssert.Contains(sender.Messages.Single().Body, "週間枠の残量：64%");
        Assert.AreEqual(DeliveryStatus.Succeeded, sent.State.RateLimitNotificationStates.Single().WindowsDeliveryStatus);
    }

    /// <summary>
    /// 予定時刻前の週間枠リセットを禁止時間中に検出した場合、終了後に同じ新期間を1回だけ通知することを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_EarlyWeeklyResetDuringQuietHours_DefersAndSendsOnce()
    {
        DateTimeOffset quietUtc = new(2026, 8, 30, 1, 0, 0, TimeSpan.Zero);
        DateTimeOffset previousResetUtc = new(2026, 9, 3, 17, 8, 0, TimeSpan.Zero);
        DateTimeOffset currentResetUtc = new(2026, 9, 5, 22, 1, 0, TimeSpan.Zero);
        RateLimitWindow previousWindow = CreateWeeklyWindow(68, previousResetUtc);
        RateLimitWindow resetWindow = CreateWeeklyWindow(100, currentResetUtc);
        InMemoryStateRepository repository = new();
        await repository.SaveAsync(
            new ApplicationState
            {
                InitialSetupCompleted = true,
                LastUsageSnapshot = CreateSnapshot(previousWindow, quietUtc.AddHours(-1)),
            },
            CancellationToken.None);
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        MutableTimeProvider timeProvider = new(quietUtc);
        RateLimitNotificationProcessor processor = CreateProcessor(stateStore, sender, timeProvider);

        NotificationProcessingResult deferred = await processor.ProcessAsync(
            CreateSnapshot(resetWindow, quietUtc),
            AppSettings.CreateDefault(),
            CancellationToken.None);

        DateTimeOffset afterQuietUtc = new(2026, 8, 30, 8, 0, 0, TimeSpan.Zero);
        timeProvider.SetUtcNow(afterQuietUtc);
        NotificationProcessingResult delivered = await processor.ProcessAsync(
            CreateSnapshot(resetWindow, afterQuietUtc),
            AppSettings.CreateDefault(),
            CancellationToken.None);
        await processor.ProcessAsync(
            CreateSnapshot(resetWindow, afterQuietUtc.AddMinutes(1)),
            AppSettings.CreateDefault(),
            CancellationToken.None);

        RateLimitNotificationState state = delivered.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(0, deferred.State.RateLimitNotificationStates.Single().WindowsAttemptCount);
        Assert.AreEqual(1, sender.SendCount);
        Assert.AreEqual(DeliveryStatus.Succeeded, state.WindowsDeliveryStatus);
        Assert.AreEqual(RateLimitResetCompletionReason.ResetTimeAdvanced, state.ResetCompletionReason);
        Assert.AreEqual(
            RateLimitNotificationPolicy.CreateRecoveryWindowId(resetWindow, afterQuietUtc),
            state.RecoveryWindowId);
    }

    /// <summary>
    /// 毎回の再起動と予定時刻の進行を挟んでも、99%から100%へ回復した取得だけで通知することを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_WeeklyFullRecoveryAcrossRestarts_NotifiesOncePerRecovery()
    {
        DateTimeOffset startUtc = new(2026, 8, 30, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new(new ApplicationState { InitialSetupCompleted = true });
        RecordingWindowsNotificationSender sender = new();
        double[] remainingPercents = [100, 100, 99, 100, 100, 99, 100, 100];
        int[] expectedSendCounts = [0, 0, 0, 1, 1, 1, 2, 2];
        AppSettings settings = AppSettings.CreateDefault() with { QuietHoursEnabled = false };

        for (int index = 0; index < remainingPercents.Length; index++)
        {
            DateTimeOffset nowUtc = startUtc.AddHours(index);
            using ApplicationStateStore stateStore = new(repository);
            RateLimitNotificationProcessor processor = CreateProcessor(
                stateStore, sender, new MutableTimeProvider(nowUtc));
            RateLimitWindow window = CreateWeeklyWindow(remainingPercents[index], nowUtc.AddDays(7));

            NotificationProcessingResult result = await processor.ProcessAsync(
                CreateSnapshot(window, nowUtc), settings, CancellationToken.None);

            Assert.AreEqual(expectedSendCounts[index], sender.SendCount, $"取得番号: {index}");
            Assert.AreEqual(expectedSendCounts[index], result.State.RateLimitNotificationStates.Count);
            Assert.IsTrue(result.State.RateLimitNotificationStates.All(state =>
                state.NotificationType == RateLimitNotificationType.LongWindowResetCompleted
                && state.WindowsDeliveryStatus == DeliveryStatus.Succeeded));
        }
    }

    /// <summary>残量100%が続き、分境界をまたいで予定が前後しても、各段階は再起動を挟んで1回だけ配送します。</summary>
    [TestMethod]
    [DataRow(48, 100, 1)]
    [DataRow(12, 100, 1)]
    [DataRow(3, 100, 1)]
    [DataRow(3, 0, 0)]
    public async Task ProcessAsync_WeeklyResetSecondsFluctuateAcrossRestarts_DeduplicatesEachChannel(
        int hours, int remaining, int expected)
    {
        DateTimeOffset start = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        DateTimeOffset reset = start.AddHours(hours);
        InMemoryStateRepository repository = new(new ApplicationState { InitialSetupCompleted = true });
        RecordingWindowsNotificationSender windows = new();
        StubGmailNotificationSender gmail = new();
        RecordingNtfySender ntfy = new();
        int[] offsets = [0, -1, 1, -59, 59, 0];
        for (int index = 0; index < offsets.Length; index++)
        {
            DateTimeOffset now = start.AddMinutes(index);
            using ApplicationStateStore store = new(repository);
            RateLimitNotificationProcessor processor = CreateProcessor(
                store, windows, new MutableTimeProvider(now), CreateAuthenticatedGmail(), gmail, ntfy);
            RateLimitWindow window = CreateWeeklyWindow(remaining, reset.AddSeconds(offsets[index]));
            NotificationProcessingResult result = await processor.ProcessAsync(
                CreateSnapshot(window, now), CreateAllChannelsSettings(), CancellationToken.None);

            Assert.AreEqual(expected, windows.SendCount);
            Assert.AreEqual(expected, gmail.SendCallCount);
            Assert.AreEqual(expected, ntfy.SendCount);
            Assert.AreEqual(expected, result.State.RateLimitNotificationStates.Count);
            Assert.AreEqual(window.ResetsAtUtc, result.State.LastUsageSnapshot?.WeeklyCandidate?.ResetsAtUtc);
        }
    }

    /// <summary>秒補正で保留時の期間や条件成立時刻を更新せず、失敗したntfyだけを期日以降に再試行します。</summary>
    [TestMethod]
    public async Task ProcessAsync_WeeklyResetSecondsChangeDuringDeferralAndRetry_KeepsOriginalState()
    {
        DateTimeOffset start = new(2026, 8, 5, 6, 0, 0, TimeSpan.Zero);
        DateTimeOffset reset = start.AddHours(12);
        using ApplicationStateStore store = new(new InMemoryStateRepository());
        RecordingWindowsNotificationSender windows = new();
        StubGmailNotificationSender gmail = new();
        RecordingNtfySender ntfy = new() { FailuresRemaining = 1 };
        MutableTimeProvider clock = new(start);
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, windows, clock, CreateAuthenticatedGmail(), gmail, ntfy);
        AppSettings settings = CreateAllChannelsSettings() with { QuietHoursEnabled = true };
        foreach ((int minutes, int seconds, int attempts) in new[] { (0, 0, 0), (60, -1, 1), (61, 1, 1), (65, 2, 2) })
        {
            DateTimeOffset now = start.AddMinutes(minutes);
            clock.SetUtcNow(now);
            NotificationProcessingResult result = await processor.ProcessAsync(
                CreateSnapshot(CreateWeeklyWindow(100, reset.AddSeconds(seconds)), now), settings, CancellationToken.None);

            RateLimitNotificationState state = result.State.RateLimitNotificationStates.Single();
            Assert.AreEqual(start, state.ConditionMetAtUtc);
            Assert.AreEqual($"reset:{reset.ToUnixTimeSeconds()}", state.RecoveryWindowId);
            Assert.AreEqual(Math.Min(1, attempts), windows.SendCount);
            Assert.AreEqual(Math.Min(1, attempts), gmail.SendCallCount);
            Assert.AreEqual(attempts, ntfy.SendCount);
        }
    }

    /// <summary>
    /// 同一取得で複数候補が成立してもWindows通知を1件だけ送り、各候補を成功として保存することを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_MultipleCandidates_SendsSingleAggregateNotification()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            sender,
            new MutableTimeProvider(nowUtc));
        UsageSnapshot snapshot = new()
        {
            CapturedAtUtc = nowUtc,
            RateLimits =
            [
                CreateFiveHourWindow(nowUtc),
                new RateLimitWindow
                {
                    LimitId = "codex",
                    Position = RateLimitPosition.Secondary,
                    Classification = RateLimitClassification.Weekly,
                    WindowDurationMinutes = 10080,
                    UsedPercent = 35,
                    RemainingPercent = 65,
                    ResetsAtUtc = nowUtc.AddHours(23),
                },
            ],
        };

        NotificationProcessingResult result = await processor.ProcessAsync(
            snapshot,
            AppSettings.CreateDefault(),
            CancellationToken.None);

        Assert.AreEqual(1, sender.SendCount);
        Assert.AreEqual("Codex利用枠のお知らせ（2件）", sender.Messages.Single().Title);
        StringAssert.Contains(sender.Messages.Single().Body, "週間枠 残り65%");
        Assert.AreEqual(2, result.State.RateLimitNotificationStates.Count);
        Assert.IsTrue(result.State.RateLimitNotificationStates.All(
            state => state.WindowsDeliveryStatus == DeliveryStatus.Succeeded));
    }

    /// <summary>
    /// Windows通知が1回失敗した場合に指定時刻以降で再送し、成功後は重複しないことを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_FirstSendFails_RetriesThenStopsAfterSuccess()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new() { FailuresRemaining = 1 };
        MutableTimeProvider timeProvider = new(nowUtc);
        RateLimitNotificationProcessor processor = CreateProcessor(stateStore, sender, timeProvider);
        RateLimitWindow window = CreateFiveHourWindow(nowUtc);

        NotificationProcessingResult failed = await processor.ProcessAsync(
            CreateSnapshot([window, CreateAuxiliaryWeeklyWindow(70)], nowUtc),
            AppSettings.CreateDefault(),
            CancellationToken.None);
        timeProvider.SetUtcNow(nowUtc.AddMinutes(4));
        await processor.ProcessAsync(
            CreateSnapshot([window, CreateAuxiliaryWeeklyWindow(68)], nowUtc.AddMinutes(4)),
            AppSettings.CreateDefault(),
            CancellationToken.None);
        timeProvider.SetUtcNow(nowUtc.AddMinutes(5));
        NotificationProcessingResult succeeded = await processor.ProcessAsync(
            CreateSnapshot([window, CreateAuxiliaryWeeklyWindow(63)], nowUtc.AddMinutes(5)),
            AppSettings.CreateDefault(),
            CancellationToken.None);
        timeProvider.SetUtcNow(nowUtc.AddMinutes(6));
        await processor.ProcessAsync(
            CreateSnapshot(window, nowUtc.AddMinutes(6)),
            AppSettings.CreateDefault(),
            CancellationToken.None);

        RateLimitNotificationState failedState = failed.State.RateLimitNotificationStates.Single();
        RateLimitNotificationState succeededState = succeeded.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(2, sender.SendCount);
        StringAssert.Contains(sender.Messages[^1].Body, "週間枠の残量：63%");
        Assert.AreEqual(DeliveryStatus.Failed, failedState.WindowsDeliveryStatus);
        Assert.AreEqual(1, failedState.WindowsAttemptCount);
        Assert.AreEqual(nowUtc.AddMinutes(5), failedState.WindowsNextRetryAtUtc);
        Assert.AreEqual(DeliveryStatus.Succeeded, succeededState.WindowsDeliveryStatus);
        Assert.AreEqual(2, succeededState.WindowsAttemptCount);
        Assert.IsNull(succeededState.WindowsNextRetryAtUtc);
    }

    /// <summary>
    /// 強制終了で残った古い送信中状態を次の正常取得で回復し、再送することを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_StaleInProgress_RetriesOnNextFetch()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        RateLimitWindow window = CreateFiveHourWindow(nowUtc);
        string recoveryWindowId = RateLimitNotificationPolicy.CreateRecoveryWindowId(window, nowUtc);
        InMemoryStateRepository repository = new();
        await repository.SaveAsync(
            new ApplicationState
            {
                InitialSetupCompleted = true,
                RateLimitNotificationStates =
                [
                    new RateLimitNotificationState
                    {
                        LimitId = "codex",
                        Position = RateLimitPosition.Primary,
                        WindowDurationMinutes = 300,
                        RecoveryWindowId = recoveryWindowId,
                        NotificationType = RateLimitNotificationType.ShortWindowRecovered,
                        NotificationStage = RateLimitNotificationStage.Recovered,
                        ConditionMetAtUtc = nowUtc.AddMinutes(-10),
                        WindowsDeliveryStatus = DeliveryStatus.InProgress,
                        WindowsAttemptCount = 1,
                        WindowsLastAttemptedAtUtc = nowUtc.AddMinutes(-10),
                    },
                ],
            },
            CancellationToken.None);
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            sender,
            new MutableTimeProvider(nowUtc));

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(window, nowUtc),
            AppSettings.CreateDefault(),
            CancellationToken.None);

        RateLimitNotificationState state = result.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(1, sender.SendCount);
        Assert.AreEqual(DeliveryStatus.Succeeded, state.WindowsDeliveryStatus);
        Assert.AreEqual(2, state.WindowsAttemptCount);
    }

    /// <summary>
    /// Windows通知が失敗し続けても最大3回で再試行を停止することを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_RepeatedFailures_StopsAfterMaximumAttempts()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new() { FailuresRemaining = 4 };
        MutableTimeProvider timeProvider = new(nowUtc);
        RateLimitNotificationProcessor processor = CreateProcessor(stateStore, sender, timeProvider);
        RateLimitWindow window = CreateFiveHourWindow(nowUtc);
        NotificationProcessingResult? result = null;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            DateTimeOffset capturedAtUtc = nowUtc.AddMinutes(attempt * 5);
            timeProvider.SetUtcNow(capturedAtUtc);
            result = await processor.ProcessAsync(
                CreateSnapshot(window, capturedAtUtc),
                AppSettings.CreateDefault(),
                CancellationToken.None);
        }

        Assert.IsNotNull(result);
        RateLimitNotificationState state = result.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(3, sender.SendCount);
        Assert.AreEqual(DeliveryStatus.Failed, state.WindowsDeliveryStatus);
        Assert.AreEqual(3, state.WindowsAttemptCount);
    }

    /// <summary>
    /// 保留終了前の通知を通常時間帯の取得でも送信しないことを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_DeferredUntilFuture_DoesNotSendEarly()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        RateLimitWindow window = CreateFiveHourWindow(nowUtc);
        InMemoryStateRepository repository = new();
        await repository.SaveAsync(
            CreateStateWithDeferredNotification(
                window,
                nowUtc.AddMinutes(-1),
                nowUtc.AddHours(1)),
            CancellationToken.None);
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            sender,
            new MutableTimeProvider(nowUtc));

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(window, nowUtc),
            AppSettings.CreateDefault() with { QuietHoursEnabled = false },
            CancellationToken.None);

        Assert.AreEqual(0, sender.SendCount);
        Assert.AreEqual(
            DeliveryStatus.NotAttempted,
            result.State.RateLimitNotificationStates.Single().WindowsDeliveryStatus);
    }

    /// <summary>
    /// 24時間を超えた保留通知を期限切れへ変更し、後日送信しないことを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_DeferredOlderThanMaximumAge_ExpiresWithoutSending()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        RateLimitWindow window = CreateFiveHourWindow(nowUtc);
        InMemoryStateRepository repository = new();
        await repository.SaveAsync(
            CreateStateWithDeferredNotification(
                window,
                nowUtc.AddHours(-25),
                nowUtc.AddHours(-24)),
            CancellationToken.None);
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            sender,
            new MutableTimeProvider(nowUtc));

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(window, nowUtc),
            AppSettings.CreateDefault() with { QuietHoursEnabled = false },
            CancellationToken.None);

        Assert.AreEqual(0, sender.SendCount);
        Assert.AreEqual(
            DeliveryStatus.Expired,
            result.State.RateLimitNotificationStates.Single().WindowsDeliveryStatus);
    }

    /// <summary>
    /// 前の利用期間の保留を期限切れにし、回復遷移のない現在期間では新規通知しないことを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_DeferredFromPreviousRecoveryWindow_ExpiresOldState()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        RateLimitWindow oldWindow = CreateFiveHourWindow(nowUtc);
        RateLimitWindow currentWindow = new()
        {
            LimitId = oldWindow.LimitId,
            Position = oldWindow.Position,
            Classification = oldWindow.Classification,
            WindowDurationMinutes = oldWindow.WindowDurationMinutes,
            UsedPercent = oldWindow.UsedPercent,
            RemainingPercent = oldWindow.RemainingPercent,
            ResetsAtUtc = oldWindow.ResetsAtUtc?.AddHours(5),
        };
        InMemoryStateRepository repository = new();
        await repository.SaveAsync(
            CreateStateWithDeferredNotification(
                oldWindow,
                nowUtc.AddHours(-1),
                nowUtc.AddMinutes(-1)),
            CancellationToken.None);
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            sender,
            new MutableTimeProvider(nowUtc));

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(currentWindow, nowUtc),
            AppSettings.CreateDefault() with { QuietHoursEnabled = false },
            CancellationToken.None);

        Assert.AreEqual(0, sender.SendCount);
        Assert.AreEqual(1, result.State.RateLimitNotificationStates.Count);
        Assert.AreEqual(
            1,
            result.State.RateLimitNotificationStates.Count(
                state => state.WindowsDeliveryStatus == DeliveryStatus.Expired));
        Assert.AreEqual(
            0,
            result.State.RateLimitNotificationStates.Count(
                state => state.WindowsDeliveryStatus == DeliveryStatus.Succeeded));
    }

    /// <summary>
    /// Windowsを無効、Gmailを有効にした場合にWindowsを送らずGmail未送信候補を保持することを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_WindowsDisabledAndGmailEnabled_PreservesGmailCandidate()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            sender,
            new MutableTimeProvider(nowUtc));
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false,
            GmailNotificationEnabled = true,
        };

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(nowUtc), nowUtc),
            settings,
            CancellationToken.None);

        RateLimitNotificationState state = result.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(0, sender.SendCount);
        Assert.AreEqual(DeliveryStatus.NotAttempted, state.WindowsDeliveryStatus);
        Assert.AreEqual(DeliveryStatus.NotAttempted, state.GmailDeliveryStatus);
    }

    /// <summary>
    /// Gmailが未送信でも、成功済みWindowsチャネルへ同じ通知を再送しないことを検証します。
    /// </summary>
    [TestMethod]
    public async Task ProcessAsync_WindowsSucceededAndGmailPending_DoesNotResendWindows()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        MutableTimeProvider timeProvider = new(nowUtc);
        RateLimitNotificationProcessor processor = CreateProcessor(stateStore, sender, timeProvider);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = true,
            GmailNotificationEnabled = true,
        };
        RateLimitWindow window = CreateFiveHourWindow(nowUtc);

        await processor.ProcessAsync(
            CreateSnapshot(window, nowUtc),
            settings,
            CancellationToken.None);
        timeProvider.SetUtcNow(nowUtc.AddMinutes(1));
        NotificationProcessingResult second = await processor.ProcessAsync(
            CreateSnapshot(window, nowUtc.AddMinutes(1)),
            settings,
            CancellationToken.None);

        RateLimitNotificationState state = second.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(1, sender.SendCount);
        Assert.AreEqual(DeliveryStatus.Succeeded, state.WindowsDeliveryStatus);
        Assert.AreEqual(DeliveryStatus.NotAttempted, state.GmailDeliveryStatus);
    }

    /// <summary>
    /// 監視失敗が3回へ達したときだけ障害通知を1回送ることを検証します。
    /// </summary>
    [TestMethod]
    public async Task NotifyMonitoringFailureAsync_ThirdFailure_SendsOnce()
    {
        DateTimeOffset nowUtc = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender sender = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            sender,
            new MutableTimeProvider(nowUtc));

        ApplicationState beforeThreshold = await processor.NotifyMonitoringFailureAsync(
            new ApplicationState { InitialSetupCompleted = true, ConsecutiveFailures = 2 },
            AppSettings.CreateDefault(),
            CancellationToken.None);
        ApplicationState notified = await processor.NotifyMonitoringFailureAsync(
            beforeThreshold with { ConsecutiveFailures = 3 },
            AppSettings.CreateDefault(),
            CancellationToken.None);
        await processor.NotifyMonitoringFailureAsync(
            notified with { ConsecutiveFailures = 3 },
            AppSettings.CreateDefault(),
            CancellationToken.None);

        Assert.AreEqual(1, sender.SendCount);
        Assert.IsTrue(notified.FailureNotificationSent);
        Assert.AreEqual(DeliveryStatus.Succeeded, notified.WindowsDeliveryResult?.Status);
    }

    /// <summary>Quiet Hours中でも既存のWindows監視障害通知を抑止せず、ntfyだけを保留することを検証します。</summary>
    [TestMethod]
    public async Task NotifyMonitoringFailureAsync_DuringQuietHours_SendsWindowsButNotNtfy()
    {
        DateTimeOffset nowUtc = new(2026, 9, 10, 1, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore stateStore = new(repository);
        RecordingWindowsNotificationSender windows = new();
        RecordingNtfySender ntfy = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            windows,
            new MutableTimeProvider(nowUtc),
            ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            NtfyNotificationEnabled = true,
        };

        ApplicationState result = await processor.NotifyMonitoringFailureAsync(
            new ApplicationState { InitialSetupCompleted = true, ConsecutiveFailures = 3 },
            settings,
            CancellationToken.None);

        Assert.AreEqual(1, windows.SendCount);
        Assert.AreEqual(0, ntfy.SendCount);
        Assert.IsTrue(result.FailureNotificationSent);
        Assert.IsFalse(result.NtfyFailureNotificationSent);
    }

    /// <summary>Windowsを無効にしてもntfyだけを独立配送できることを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_WindowsDisabledNtfyEnabled_SendsOnlyNtfy()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        RecordingWindowsNotificationSender windows = new();
        RecordingNtfySender ntfy = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, windows, new MutableTimeProvider(now), ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false,
            GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true,
            QuietHoursEnabled = false,
        };

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(now), now), settings, CancellationToken.None);

        Assert.AreEqual(0, windows.SendCount);
        Assert.AreEqual(1, ntfy.SendCount);
        Assert.AreEqual(DeliveryStatus.Succeeded, result.State.RateLimitNotificationStates.Single().NtfyDeliveryStatus);
    }

    /// <summary>取得後に時刻が進んでも、ntfy有効化直後の同一Snapshotで成立した通知を取りこぼさないことを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_NtfyJustEnabledWithOlderSnapshot_SendsFirstCandidate()
    {
        DateTimeOffset capturedAtUtc = new(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new(CreateStateBeforeShortWindowRecovery());
        using ApplicationStateStore stateStore = new(repository);
        RecordingNtfySender ntfy = new();
        MutableTimeProvider clock = new(capturedAtUtc.AddSeconds(2));
        RateLimitNotificationProcessor processor = CreateProcessor(
            stateStore,
            new RecordingWindowsNotificationSender(),
            clock,
            ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false,
            GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true,
            QuietHoursEnabled = false,
        };

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(capturedAtUtc), capturedAtUtc),
            settings,
            CancellationToken.None);

        Assert.AreEqual(capturedAtUtc, result.State.NtfyDeliveryEnabledSinceUtc);
        Assert.AreEqual(1, ntfy.SendCount);
        Assert.AreEqual(
            DeliveryStatus.Succeeded,
            result.State.RateLimitNotificationStates.Single().NtfyDeliveryStatus);
    }

    /// <summary>ntfy一時失敗を5分後に1回だけ再試行し、Windowsを再送しないことを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_NtfyTransientFailure_RetriesOnceWithoutWindowsResend()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        RecordingWindowsNotificationSender windows = new();
        RecordingNtfySender ntfy = new() { FailuresRemaining = 1 };
        MutableTimeProvider clock = new(now);
        RateLimitNotificationProcessor processor = CreateProcessor(store, windows, clock, ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true,
            QuietHoursEnabled = false,
        };

        await processor.ProcessAsync(CreateSnapshot(CreateFiveHourWindow(now), now), settings, CancellationToken.None);
        clock.SetUtcNow(now.AddMinutes(4));
        await processor.ProcessAsync(CreateSnapshot(CreateFiveHourWindow(now.AddMinutes(4)), now.AddMinutes(4)), settings, CancellationToken.None);
        clock.SetUtcNow(now.AddMinutes(5));
        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(now.AddMinutes(5)), now.AddMinutes(5)), settings, CancellationToken.None);

        Assert.AreEqual(1, windows.SendCount);
        Assert.AreEqual(2, ntfy.SendCount);
        Assert.AreEqual(2, result.State.RateLimitNotificationStates.Single().NtfyAttemptCount);
        Assert.AreEqual(DeliveryStatus.Succeeded, result.State.RateLimitNotificationStates.Single().NtfyDeliveryStatus);
    }

    /// <summary>ntfyが2回失敗した後は次の正常取得でも3回目を送らないことを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_NtfyFailsTwice_DoesNotRetryThirdTime()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        MutableTimeProvider clock = new(now);
        RecordingNtfySender ntfy = new() { FailuresRemaining = 2 };
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, new RecordingWindowsNotificationSender(), clock, ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false, GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true, QuietHoursEnabled = false,
        };

        await processor.ProcessAsync(CreateSnapshot(CreateFiveHourWindow(now), now), settings, CancellationToken.None);
        clock.SetUtcNow(now.AddMinutes(5));
        await processor.ProcessAsync(CreateSnapshot(CreateFiveHourWindow(now.AddMinutes(5)), now.AddMinutes(5)), settings, CancellationToken.None);
        clock.SetUtcNow(now.AddMinutes(10));
        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(now.AddMinutes(10)), now.AddMinutes(10)), settings, CancellationToken.None);

        Assert.AreEqual(2, ntfy.SendCount);
        Assert.AreEqual(2, result.State.RateLimitNotificationStates.Single().NtfyAttemptCount);
        Assert.AreEqual(DeliveryStatus.Failed, result.State.RateLimitNotificationStates.Single().NtfyDeliveryStatus);
    }

    /// <summary>Quiet Hours中はntfyを保留し、解除後に有効な候補を1回だけ送ることを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_NtfyDuringQuietHours_DefersThenSendsOnce()
    {
        DateTimeOffset quiet = new(2026, 9, 9, 1, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        MutableTimeProvider clock = new(quiet);
        RecordingNtfySender ntfy = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, new RecordingWindowsNotificationSender(), clock, ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false,
            GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true,
        };

        await processor.ProcessAsync(CreateSnapshot(CreateFiveHourWindow(quiet), quiet), settings, CancellationToken.None);
        Assert.AreEqual(0, ntfy.SendCount);

        DateTimeOffset afterQuiet = quiet.AddHours(7);
        clock.SetUtcNow(afterQuiet);
        await processor.ProcessAsync(CreateSnapshot(CreateFiveHourWindow(afterQuiet), afterQuiet), settings, CancellationToken.None);
        await processor.ProcessAsync(CreateSnapshot(CreateFiveHourWindow(afterQuiet.AddMinutes(1)), afterQuiet.AddMinutes(1)), settings, CancellationToken.None);

        Assert.AreEqual(1, ntfy.SendCount);
    }

    /// <summary>Topic再生成後は旧Topicの失敗通知を再試行しないことを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_NtfyTopicRegenerated_ExpiresOldTopicRetry()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        MutableTimeProvider clock = new(now);
        RecordingNtfySender ntfy = new() { FailuresRemaining = 1 };
        StubNtfyTopicStore topics = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, new RecordingWindowsNotificationSender(), clock,
            ntfyNotificationSender: ntfy, ntfyTopicStore: topics);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false,
            GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true,
            QuietHoursEnabled = false,
        };

        await processor.ProcessAsync(CreateSnapshot(CreateFiveHourWindow(now), now), settings, CancellationToken.None);
        topics.Topic = new NtfyTopic { Value = "new-secret-topic", GenerationId = "generation-2", CreatedAtUtc = now.AddMinutes(1) };
        clock.SetUtcNow(now.AddMinutes(5));
        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(now.AddMinutes(5)), now.AddMinutes(5)), settings, CancellationToken.None);

        Assert.AreEqual(1, ntfy.SendCount);
        Assert.AreEqual(DeliveryStatus.Expired, result.State.RateLimitNotificationStates.Single().NtfyDeliveryStatus);
    }

    /// <summary>再起動で残ったntfy送信中状態を5分後に2回目として復旧することを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_StaleNtfyInProgress_RetriesWithoutResettingAttemptCount()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 5, 0, TimeSpan.Zero);
        RateLimitWindow window = CreateFiveHourWindow(now);
        ApplicationState initial = CreateStateBeforeShortWindowRecovery() with
        {
            NtfyDeliveryEnabledLastObserved = true,
            NtfyDeliveryEnabledSinceUtc = now.AddHours(-1),
            NtfyTopicGenerationId = "generation-1",
            RateLimitNotificationStates =
            [
                new RateLimitNotificationState
                {
                    LimitId = "codex", Position = RateLimitPosition.Primary, WindowDurationMinutes = 300,
                    RecoveryWindowId = RateLimitNotificationPolicy.CreateRecoveryWindowId(window, now),
                    NotificationType = RateLimitNotificationType.ShortWindowRecovered,
                    NotificationStage = RateLimitNotificationStage.Recovered,
                    ConditionMetAtUtc = now.AddMinutes(-5), NtfyDeliveryStatus = DeliveryStatus.InProgress,
                    NtfyAttemptCount = 1, NtfyLastAttemptedAtUtc = now.AddMinutes(-5),
                    NtfyTopicGenerationId = "generation-1",
                },
            ],
        };
        InMemoryStateRepository repository = new(initial);
        using ApplicationStateStore store = new(repository);
        RecordingNtfySender ntfy = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, new RecordingWindowsNotificationSender(), new MutableTimeProvider(now), ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false, GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true, QuietHoursEnabled = false,
        };

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(window, now), settings, CancellationToken.None);

        Assert.AreEqual(1, ntfy.SendCount);
        Assert.AreEqual(2, result.State.RateLimitNotificationStates.Single().NtfyAttemptCount);
        Assert.AreEqual(DeliveryStatus.Succeeded, result.State.RateLimitNotificationStates.Single().NtfyDeliveryStatus);
    }

    /// <summary>24時間を超えたntfy再試行候補を送信せず期限切れとして除外することを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_NtfyRetryOlderThanDay_ExpiresWithoutSending()
    {
        DateTimeOffset now = new(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        RateLimitWindow window = CreateFiveHourWindow(now);
        ApplicationState initial = CreateStateBeforeShortWindowRecovery() with
        {
            NtfyDeliveryEnabledLastObserved = true,
            NtfyDeliveryEnabledSinceUtc = now.AddDays(-2),
            NtfyTopicGenerationId = "generation-1",
            RateLimitNotificationStates =
            [
                new RateLimitNotificationState
                {
                    LimitId = "codex", Position = RateLimitPosition.Primary, WindowDurationMinutes = 300,
                    RecoveryWindowId = RateLimitNotificationPolicy.CreateRecoveryWindowId(window, now),
                    NotificationType = RateLimitNotificationType.ShortWindowRecovered,
                    NotificationStage = RateLimitNotificationStage.Recovered,
                    ConditionMetAtUtc = now.AddHours(-25), NtfyDeliveryStatus = DeliveryStatus.Failed,
                    NtfyAttemptCount = 1, NtfyLastAttemptedAtUtc = now.AddHours(-25),
                    NtfyNextRetryAtUtc = now.AddHours(-24), NtfyFailureKind = NtfyDeliveryFailureKind.Transient,
                    NtfyTopicGenerationId = "generation-1",
                },
            ],
        };
        InMemoryStateRepository repository = new(initial);
        using ApplicationStateStore store = new(repository);
        RecordingNtfySender ntfy = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, new RecordingWindowsNotificationSender(), new MutableTimeProvider(now), ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false, GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true, QuietHoursEnabled = false,
        };

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(window, now), settings, CancellationToken.None);

        Assert.AreEqual(0, ntfy.SendCount);
        Assert.AreEqual(DeliveryStatus.Expired, result.State.RateLimitNotificationStates.Single().NtfyDeliveryStatus);
    }

    /// <summary>同じ取得の短期回復と週間警告を1件のntfy通知へ集約することを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_NtfyMultipleCandidates_AggregatesOnce()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        RecordingNtfySender ntfy = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, new RecordingWindowsNotificationSender(), new MutableTimeProvider(now), ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            WindowsNotificationEnabled = false,
            GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true,
            QuietHoursEnabled = false,
        };

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot([CreateFiveHourWindow(now), CreateWeeklyWindow(65, now.AddHours(20))], now),
            settings,
            CancellationToken.None);

        Assert.AreEqual(1, ntfy.SendCount);
        StringAssert.Contains(ntfy.Messages.Single().Title, "2件");
        Assert.AreEqual(2, result.State.RateLimitNotificationStates.Count(item => item.NtfyDeliveryStatus == DeliveryStatus.Succeeded));
    }

    /// <summary>WindowsとGmailが成功してもntfy失敗を独立した状態として保存することを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_WindowsAndGmailSucceedNtfyFails_StoresIndependentStates()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        StubGmailAuthenticationService authentication = CreateAuthenticatedGmail();
        StubGmailNotificationSender gmail = new();
        RecordingNtfySender ntfy = new() { FailuresRemaining = 1 };
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, new RecordingWindowsNotificationSender(), new MutableTimeProvider(now), authentication, gmail, ntfy);

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(now), now), CreateAllChannelsSettings(), CancellationToken.None);

        RateLimitNotificationState state = result.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(DeliveryStatus.Succeeded, state.WindowsDeliveryStatus);
        Assert.AreEqual(DeliveryStatus.Succeeded, state.GmailDeliveryStatus);
        Assert.AreEqual(DeliveryStatus.Failed, state.NtfyDeliveryStatus);
    }

    /// <summary>Windows失敗時にもntfy成功を独立して保存することを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_WindowsFailsNtfySucceeds_StoresIndependentStates()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        RecordingWindowsNotificationSender windows = new() { FailuresRemaining = 1 };
        RecordingNtfySender ntfy = new();
        RateLimitNotificationProcessor processor = CreateProcessor(store, windows, new MutableTimeProvider(now), ntfyNotificationSender: ntfy);
        AppSettings settings = AppSettings.CreateDefault() with
        {
            GmailNotificationEnabled = false,
            NtfyNotificationEnabled = true,
            QuietHoursEnabled = false,
        };

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(now), now), settings, CancellationToken.None);

        RateLimitNotificationState state = result.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(DeliveryStatus.Failed, state.WindowsDeliveryStatus);
        Assert.AreEqual(DeliveryStatus.Succeeded, state.NtfyDeliveryStatus);
    }

    /// <summary>Gmail失敗時にもntfy成功を独立して保存することを検証します。</summary>
    [TestMethod]
    public async Task ProcessAsync_GmailFailsNtfySucceeds_StoresIndependentStates()
    {
        DateTimeOffset now = new(2026, 9, 9, 8, 0, 0, TimeSpan.Zero);
        InMemoryStateRepository repository = new();
        using ApplicationStateStore store = new(repository);
        StubGmailNotificationSender gmail = new() { Exception = new InvalidOperationException("テスト用恒久障害") };
        RecordingNtfySender ntfy = new();
        RateLimitNotificationProcessor processor = CreateProcessor(
            store, new RecordingWindowsNotificationSender(), new MutableTimeProvider(now), CreateAuthenticatedGmail(), gmail, ntfy);
        AppSettings settings = CreateAllChannelsSettings() with { WindowsNotificationEnabled = false };

        NotificationProcessingResult result = await processor.ProcessAsync(
            CreateSnapshot(CreateFiveHourWindow(now), now), settings, CancellationToken.None);

        RateLimitNotificationState state = result.State.RateLimitNotificationStates.Single();
        Assert.AreEqual(DeliveryStatus.Failed, state.GmailDeliveryStatus);
        Assert.AreEqual(DeliveryStatus.Succeeded, state.NtfyDeliveryStatus);
    }

    /// <summary>全通知チャネルを有効にしたテスト設定を生成します。</summary>
    private static AppSettings CreateAllChannelsSettings() => AppSettings.CreateDefault() with
    {
        WindowsNotificationEnabled = true,
        GmailNotificationEnabled = true,
        GmailRecipient = "recipient@example.com",
        NtfyNotificationEnabled = true,
        QuietHoursEnabled = false,
    };

    /// <summary>本番Gmail配送が可能なテスト認証状態を生成します。</summary>
    private static StubGmailAuthenticationService CreateAuthenticatedGmail() => new()
    {
        Status = new GmailAuthenticationStatus
        {
            State = GmailAuthenticationState.Authenticated,
            HasClientConfiguration = true,
            AuthenticatedEmailAddress = "sender@example.com",
        },
    };

    /// <summary>
    /// テスト対象の通知プロセッサーを生成します。
    /// </summary>
    /// <param name="stateStore">状態ストアです。</param>
    /// <param name="sender">記録用Windows通知送信先です。</param>
    /// <param name="timeProvider">テスト用時刻提供元です。</param>
    /// <returns>テスト対象の通知プロセッサーです。</returns>
    private static RateLimitNotificationProcessor CreateProcessor(
        ApplicationStateStore stateStore,
        RecordingWindowsNotificationSender sender,
        TimeProvider timeProvider,
        IGmailAuthenticationStatusProvider? gmailStatusProvider = null,
        IGmailNotificationSender? gmailNotificationSender = null,
        INtfyNotificationSender? ntfyNotificationSender = null,
        INtfyTopicStore? ntfyTopicStore = null)
    {
        return new RateLimitNotificationProcessor(
            stateStore,
            sender,
            gmailStatusProvider ?? new StubGmailAuthenticationService(),
            gmailNotificationSender ?? new StubGmailNotificationSender(),
            timeProvider,
            NullLogger<RateLimitNotificationProcessor>.Instance,
            ntfyTopicStore ?? new StubNtfyTopicStore(),
            ntfyNotificationSender);
    }

    /// <summary>
    /// 回復済みの5時間枠を生成します。
    /// </summary>
    /// <param name="capturedAtUtc">取得UTC時刻です。</param>
    /// <returns>回復済みの5時間枠です。</returns>
    private static RateLimitWindow CreateFiveHourWindow(DateTimeOffset capturedAtUtc)
    {
        return new RateLimitWindow
        {
            LimitId = "codex",
            Position = RateLimitPosition.Primary,
            Classification = RateLimitClassification.FiveHour,
            WindowDurationMinutes = 300,
            UsedPercent = 1,
            RemainingPercent = 99,
            ResetsAtUtc = new DateTimeOffset(2026, 8, 6, 0, 0, 0, TimeSpan.Zero),
        };
    }

    /// <summary>期間IDを固定し、通知条件を成立させず補助表示だけに使用する週間枠を生成します。</summary>
    /// <param name="remainingPercent">表示する週間枠残量です。</param>
    /// <returns>取得間で同じリセット期間を表す週間枠です。</returns>
    private static RateLimitWindow CreateAuxiliaryWeeklyWindow(double remainingPercent)
    {
        return new RateLimitWindow
        {
            LimitId = "codex",
            Position = RateLimitPosition.Secondary,
            Classification = RateLimitClassification.Weekly,
            WindowDurationMinutes = 10080,
            UsedPercent = 100 - remainingPercent,
            RemainingPercent = remainingPercent,
            ResetsAtUtc = new DateTimeOffset(2026, 8, 12, 8, 0, 0, TimeSpan.Zero),
        };
    }

    /// <summary>
    /// 指定残量とリセット時刻を持つ週間枠を生成します。
    /// </summary>
    /// <param name="remainingPercent">残量パーセントです。</param>
    /// <param name="resetsAtUtc">次回リセット予定UTC時刻です。</param>
    /// <returns>テスト用週間枠です。</returns>
    private static RateLimitWindow CreateWeeklyWindow(
        double remainingPercent,
        DateTimeOffset resetsAtUtc)
    {
        return new RateLimitWindow
        {
            LimitId = "codex",
            Position = RateLimitPosition.Secondary,
            Classification = RateLimitClassification.Weekly,
            WindowDurationMinutes = 10080,
            UsedPercent = 100D - remainingPercent,
            RemainingPercent = remainingPercent,
            ResetsAtUtc = resetsAtUtc,
        };
    }

    /// <summary>
    /// 1つの利用枠を含むスナップショットを生成します。
    /// </summary>
    /// <param name="window">含める利用枠です。</param>
    /// <param name="capturedAtUtc">取得UTC時刻です。</param>
    /// <returns>テスト用スナップショットです。</returns>
    private static UsageSnapshot CreateSnapshot(RateLimitWindow window, DateTimeOffset capturedAtUtc)
    {
        return CreateSnapshot([window], capturedAtUtc);
    }

    /// <summary>複数利用枠を含むスナップショットを生成します。</summary>
    /// <param name="windows">同じ正常取得で観測した利用枠です。</param>
    /// <param name="capturedAtUtc">取得UTC時刻です。</param>
    /// <returns>指定利用枠を保持するスナップショットです。</returns>
    private static UsageSnapshot CreateSnapshot(
        IReadOnlyList<RateLimitWindow> windows,
        DateTimeOffset capturedAtUtc)
    {
        return new UsageSnapshot
        {
            CapturedAtUtc = capturedAtUtc,
            RateLimits = windows,
        };
    }

    /// <summary>
    /// 指定利用枠の短期回復通知を保留中として含むアプリケーション状態を生成します。
    /// </summary>
    /// <param name="window">通知対象の利用枠です。</param>
    /// <param name="conditionMetAtUtc">通知条件が成立したUTC時刻です。</param>
    /// <param name="deferredUntilUtc">保留終了UTC時刻です。</param>
    /// <returns>保留通知を1件含む状態です。</returns>
    private static ApplicationState CreateStateWithDeferredNotification(
        RateLimitWindow window,
        DateTimeOffset conditionMetAtUtc,
        DateTimeOffset deferredUntilUtc)
    {
        return new ApplicationState
        {
            InitialSetupCompleted = true,
            RateLimitNotificationStates =
            [
                new RateLimitNotificationState
                {
                    LimitId = window.LimitId ?? string.Empty,
                    Position = window.Position,
                    WindowDurationMinutes = window.WindowDurationMinutes ?? 0,
                    RecoveryWindowId = RateLimitNotificationPolicy.CreateRecoveryWindowId(
                        window,
                        conditionMetAtUtc),
                    NotificationType = RateLimitNotificationType.ShortWindowRecovered,
                    NotificationStage = RateLimitNotificationStage.Recovered,
                    ConditionMetAtUtc = conditionMetAtUtc,
                    WindowsDeliveryStatus = DeliveryStatus.NotAttempted,
                    DeferredUntilUtc = deferredUntilUtc,
                },
            ],
        };
    }

    /// <summary>
    /// 短期枠が98%から回復する直前の状態を生成します。
    /// </summary>
    /// <returns>短期枠の低下基準を含む状態です。</returns>
    private static ApplicationState CreateStateBeforeShortWindowRecovery()
    {
        return new ApplicationState
        {
            InitialSetupCompleted = true,
            RateLimitRecoveryStates =
            [
                new RateLimitRecoveryState
                {
                    LimitId = "codex",
                    Position = RateLimitPosition.Primary,
                    WindowDurationMinutes = 300,
                    HasObservation = true,
                    WasBelowThreshold = true,
                    LastRemainingPercent = 98,
                    RecoveryBaselineRemainingPercent = 98,
                },
            ],
        };
    }

    /// <summary>
    /// メモリ上だけで状態を保持するテスト用リポジトリです。
    /// </summary>
    private sealed class InMemoryStateRepository : IApplicationStateRepository
    {
        private ApplicationState state;

        /// <summary>既定の回復直前状態または指定状態でリポジトリを初期化します。</summary>
        public InMemoryStateRepository(ApplicationState? state = null) =>
            this.state = state ?? CreateStateBeforeShortWindowRecovery();

        /// <summary>
        /// 現在の状態を返します。
        /// </summary>
        /// <param name="cancellationToken">読み込みのキャンセル通知です。</param>
        /// <returns>現在の状態です。</returns>
        public Task<ApplicationState> LoadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(state);
        }

        /// <summary>
        /// 状態をメモリへ保存します。
        /// </summary>
        /// <param name="state">保存する状態です。</param>
        /// <param name="cancellationToken">保存のキャンセル通知です。</param>
        public Task SaveAsync(ApplicationState state, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(state);
            cancellationToken.ThrowIfCancellationRequested();
            this.state = state;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Windows通知の送信回数を記録します。
    /// </summary>
    private sealed class RecordingWindowsNotificationSender : IWindowsNotificationSender
    {
        /// <summary>
        /// 送信時に発生させる残り失敗回数を取得または設定します。
        /// </summary>
        public int FailuresRemaining { get; set; }

        /// <summary>
        /// 送信されたWindows通知を取得します。
        /// </summary>
        public List<WindowsNotificationMessage> Messages { get; } = [];

        /// <summary>
        /// Windows通知の送信回数を取得します。
        /// </summary>
        public int SendCount { get; private set; }

        /// <summary>
        /// 通知内容を検証して送信回数を増やします。
        /// </summary>
        /// <param name="message">通知内容です。</param>
        /// <param name="cancellationToken">送信のキャンセル通知です。</param>
        /// <returns>完了済みの非同期処理です。</returns>
        public Task SendAsync(
            WindowsNotificationMessage message,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(message);
            cancellationToken.ThrowIfCancellationRequested();
            Messages.Add(message);
            SendCount++;
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new InvalidOperationException("テスト用のWindows通知失敗です。");
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>固定Topicをメモリ上で返すテスト用ストアです。</summary>
    private sealed class StubNtfyTopicStore : INtfyTopicStore
    {
        /// <summary>読み込み時に返すTopicを取得または設定します。</summary>
        public NtfyTopic? Topic { get; set; } = new() { Value = "secret-test-topic", GenerationId = "generation-1", CreatedAtUtc = DateTimeOffset.UtcNow };

        /// <inheritdoc />
        public Task<NtfyTopic?> LoadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Topic);
        }

        /// <inheritdoc />
        public Task SaveAsync(NtfyTopic value, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(value);
            cancellationToken.ThrowIfCancellationRequested();
            Topic = value;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task DeleteAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Topic = null;
            return Task.CompletedTask;
        }
    }

    /// <summary>送信回数と一時失敗を制御するntfyテスト送信先です。</summary>
    private sealed class RecordingNtfySender : INtfyNotificationSender
    {
        /// <summary>送信時に発生させる残り失敗回数を取得または設定します。</summary>
        public int FailuresRemaining { get; set; }

        /// <summary>送信要求回数を取得します。</summary>
        public int SendCount { get; private set; }

        /// <summary>送信要求された表示メッセージを取得します。</summary>
        public List<NtfyNotificationMessage> Messages { get; } = [];

        /// <inheritdoc />
        public Task SendAsync(NtfyTopic topic, NtfyNotificationMessage message, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(topic);
            ArgumentNullException.ThrowIfNull(message);
            cancellationToken.ThrowIfCancellationRequested();
            SendCount++;
            Messages.Add(message);
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new NtfyDeliveryException("一時障害", NtfyDeliveryFailureKind.Transient);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 現在時刻をテストから変更できる時刻提供元です。
    /// </summary>
    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset utcNow;

        /// <summary>
        /// 初期UTC時刻を受け取ります。
        /// </summary>
        /// <param name="utcNow">初期UTC時刻です。</param>
        public MutableTimeProvider(DateTimeOffset utcNow)
        {
            this.utcNow = utcNow;
        }

        /// <summary>
        /// 現在のUTC時刻を返します。
        /// </summary>
        /// <returns>設定済みUTC時刻です。</returns>
        public override DateTimeOffset GetUtcNow() => utcNow;

        /// <summary>
        /// テストで使用するUTCタイムゾーンを返します。
        /// </summary>
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        /// <summary>
        /// 現在のUTC時刻を変更します。
        /// </summary>
        /// <param name="value">新しいUTC時刻です。</param>
        public void SetUtcNow(DateTimeOffset value) => utcNow = value;
    }
}
