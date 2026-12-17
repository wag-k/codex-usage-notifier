# Codex Usage Notifier

Codex App Serverが返す任意の利用枠をWindows上で観測し、利用枠の期間と状態に応じてWindows、Gmail、または匿名ntfyへ通知する常駐アプリです。

短期枠の回復と、長期枠のリセット前に残量が多い状態、および長期枠の新しい利用期間の開始を見逃さず、必要な開発作業を適切なタイミングで計画できるようにすることを目的とします。

> [!NOTE]
> 初版は「利用枠の監視と通知」に限定します。  
> バックログの自動実行や、作業完了後のバックログ更新は将来機能として設計上の拡張余地だけを確保します。

> [!WARNING]
> 現在は初回Public Betaです。MIT Licenseで無償公開しますが、コード署名、インストーラー、自動更新は未実装です。配布ZIPとSHA-256を確認し、内容を理解したうえで利用してください。

Gmail通知とntfyスマホ通知は任意です。外部通知を設定しなくても、Windows通知だけでCodex Usage Notifierを利用できます。Gmailを使う場合は利用者自身のデスクトップアプリ用OAuthクライアントが必要です。ntfyはアカウント不要で利用できます。

## スクリーンショット

![Codex Usage Notifierの利用枠ダッシュボード](./docs/images/dashboard-overview.jpg)

5時間枠が未観測で、週間枠だけを取得できた場合の表示例です。利用率や時刻は撮影時点の値で、Googleアカウントは概要画面上でマスクしています。

週間枠のカードとグラフは通常のCodex週間枠を表示します。Luna予備枠も取得できた場合は、カードの使用率に「使用率 35%（Luna予備 0%）」のように予備枠の**使用率**を併記します。0%も表示し、予備枠を取得できない場合は括弧を表示しません。通常の週間枠がない場合は未観測とし、予備枠の残量で代用しません。

## 主な機能

- タスクトレイに常駐
- Codex App Serverから利用枠を取得
- App Serverが返す全limitIdと全利用枠を表示・履歴保存
- LimitId・位置・ウィンドウ長で識別した複数利用枠を同時に通知対象化
- FiveHourなどの短期枠が回復したときに通知
- Weeklyなどの長期枠で、リセット前に残量が多いときに段階通知
- 長期枠のリセット後に再取得し、新しい利用期間の開始を確認して通知
- Windows通知に対応し、任意でGmail OAuth認証、Gmail APIテスト送信、およびGmail本番通知を利用可能
- アカウント不要の匿名ntfyでAndroid／iPhoneへスマホ通知を配送
- PC起動時・スリープ復帰時にも利用枠を確認
- 同じリセット期間・通知種別・通知段階についての重複通知を防止
- 深夜の通知を保留し、通知可能時刻に再取得・再判定
- タスクトレイから本番状態を変更しない6種類のテスト通知を送信
- WPF設定画面から通知・監視設定を検証、保存し、再起動なしで反映
- 利用履歴をJSONLへ保存し、90日を超えた正常行を安全に保守
- 保存済み履歴から5時間枠・週間枠の使用率推移を24時間／7日／30日／90日で表示
- 日付別ログを保存し、30日を超えた対象ログだけを保守
- 一時的な通信失敗から自動復旧
- Windowsログイン時の自動起動をCurrentUserのRunキーで管理

## 初版の通知方針

通知の目的は利用枠の期間によって分けます。`primary`と`secondary`は位置情報であり、位置だけで短期枠・長期枠とは判断しません。

### 短期枠の回復通知

FiveHourなどの短期枠では、残量が設定閾値（初期値99%）以上まで回復し、直前の回復通知後に少なくとも1ポイント低い残量を観測している場合に回復を通知します。`resetsAt`の有無にかかわらず、初回観測が100%の場合や100%の状態が続く場合は通知しません。低下後の最小残量と回復連番を永続化し、1ポイント未満ずつ回復した場合も、観測した最小値から合計1ポイント以上回復した時点で最大1回通知します。通知には配送判断に使った同じ正常取得の週間枠残量も補助情報として表示します。週間枠がない場合は0%ではなく「未観測」と表示し、短期回復の成立条件には使用しません。300分枠はFiveHour候補ですが、すべてのプランや環境で返されるとは限りません。存在しない場合もエラーにせず、画面に「5時間枠：未観測」と表示します。

### 長期枠のリセット前通知

Weeklyなどの長期枠では、リセット前に残量を確認できるよう、同じリセット期間につき各段階を最大1回通知します。残量100%でも、早期・通常・最終の各段階で条件を満たすと通知します。保存したリセット予定時刻との差が前後1分未満なら、同じ段階の通知を繰り返しません。

| 段階 | リセットまで | 残量 |
|---|---:|---:|
| 早期通知 | 120時間以内 | 75%以上 |
| 通常通知 | 24時間以内 | 20%以上 |
| 最終通知 | 6時間以内 | 10%以上 |

未使用分が次の利用期間へ繰り越されることは確認できていません。本アプリでは、リセット前に残量を確認できるよう通知します。期限を過ぎたリセット前通知は送りません。`resetsAt`がない長期枠では残り時間を推定せず、Early／Standard／Final通知を行いません。

### 長期枠のリセット完了通知

前回と今回の正常取得を比較し、前回の残量が99%以下で今回の残量が100%へ戻った場合だけ通知対象とします。100%未満への回復では通知しません。初回観測が100%の場合や100%が続く場合は、予定時刻が進んでも回復通知しません。この条件を満たし、`resetsAt`が1分以上次の期間へ進んだ場合は`ResetTimeAdvanced`、同一利用枠の`usedPercent`が設定閾値以上低下した場合は`UsageDropInference`として、新しい利用期間の開始を通知します。実際のリセットが前回の予定時刻より早く発生した場合も、最初に変化を観測した取得で判定します。両方が成立する場合は`ResetTimeAdvanced`を優先し、秒単位の時刻補正だけでは通知しません。使用率低下閾値の初期値は50ポイントで、`resetsAt`がない場合も適用できます。タイマーが予定時刻へ到達しただけでは通知済み状態を確定しません。

通知設定はLimitId・Position・WindowDurationMinutesごとに保持し、複数の利用枠を同時に有効化できます。既定ではFiveHourの短期回復通知、WeeklyのEarly／Standard／Final／リセット完了通知を有効にし、Unknown枠は表示・履歴・新規検出ログだけを行って通知しません。

通知禁止時間の初期値は `00:00～07:00` です。禁止時間中の通知は保留し、終了後に再取得します。リセット前通知は条件と期限を再判定し、リセット完了通知は新しい期間を確認後に送信できます。

## 通知例

短期枠の回復通知：

```text
Codexの短期利用枠が回復しました

対象：5時間枠
短期枠の残量：100%
週間枠の残量：63%
次回リセット：2026/08/04 18:30
```

週間枠のリセット前通知：

```text
Codex週間枠のリセットが近づいています

残り使用量：65%
リセットまで：23時間
リセット予定：2026/08/05 09:30

実行したい作業がある場合は、バックログを確認してください。
```

## 想定環境

- Windows 11
- .NET 8
- WPF
- Codex CLIがインストール済み
- Codex CLIでChatGPTアカウントにログイン済み
- Gmail通知は任意。使う場合だけGoogleアカウントと利用者自身のGoogle Cloudプロジェクトが必要

## 現在の実装状況

初回Public Betaに必要なWindows CI、再現可能restore、win-x64自己完結配布ZIP、SHA-256検証まで実装しています。公開前Release Gateとして、将来版状態の保護、Gmail認証異常の厳密化、単一起動、状態表示の正確性も実装済みです。

- `codex app-server`を本アプリ所有の子プロセスとして起動
- stdin/stdoutのJSONL形式で`initialize`、`initialized`、`account/rateLimits/read`を実行
- `rateLimitsByLimitId`の全limitId・全位置を保持し、一覧が省略またはnullの場合だけ`rateLimits`を参照。使用率が欠落した枠は残量100%とみなさず、未観測として扱います。
- 回復通知は対象枠の残量の変化を知らせます。アカウントで通常の利用が再開できるかどうかは、残量やリセット時刻からは判断できません。
- `primary`／`secondary`を意味ではなく位置として保持
- 300分を5時間枠候補、10080分を週間枠候補、それ以外をUnknownとして分類
- 全利用枠を画面、観測履歴、機密情報を除いた診断ログへ出力
- 利用枠ごとの通知種類設定と複数枠を同時評価する通知ポリシーを実装
- 初観測のLimitId・位置・ウィンドウ長の組み合わせをログへ記録
- 同時取得要求の集約、更新通知後のデバウンス再取得、段階的な再接続
- Codex CLIは既定でPATH上の`codex`を使用し、必要なら実行コマンドまたはパスを設定可能
- WindowsApps配下の実体ファイルをコピーせず、本アプリが起動した子プロセスだけを管理
- 1時間ごとの補助確認、次回リセット60秒後の確認、スリープ復帰時の即時確認
- 短期枠回復と長期枠のEarly／Standard／Final／Completed判定
- 複合キーによる通知状態保存と通知禁止時間終了後の再取得
- 共有タスクトレイアイコンからのWindowsバルーン通知
- 同一取得で成立した複数候補を1件のWindowsバルーンへ集約
- Windows通知失敗の5分間隔・最大3回再試行と、古い送信中状態の回復
- Early／Standard／Finalを重複しない時間帯として判定
- 24時間を超えた保留と現在期間に一致しない保留を期限切れとして除外
- Windows、Gmail、ntfyの配送状態を独立して保持し、成功済みチャネルへ再送しない
- 匿名ntfyを第三の独立チャネルとして追加し、同一取得候補を1件へ集約、Quiet Hours保留・5分後1回再試行・再起動復旧に対応
- 160ビット乱数の秘密TopicをDPAPI CurrentUserで保護し、既定マスク、コピー、再生成、Android購読リンク、状態を汚さないテスト通知を提供
- `resetsAt`なしの短期枠回復連番と長期枠の`UsageDropInference`を状態保存
- 状態を変更しない6種類のテスト通知をタスクトレイから個別送信
- タスクトレイと状態画面から開けるWPF設定画面
- Windows通知、通知禁止時間、補助確認間隔、自動起動設定値、短期・長期通知の既定値を編集
- 入力理由を併記する検証、保存、キャンセル、初期値復元、未保存変更の破棄確認
- 保存後に取得を即時実行せず、補助確認タイマーと表示を再設定
- 取得済みの全利用枠と適用通知設定を表示し、Unknownは設定画面から有効化しない
- Googleデスクトップアプリ向けOAuth 2.0を、システム既定ブラウザー、PKCE、ローカルループバックで実行
- Gmail送信専用権限と最小限のOpenID Connect権限で認証済みアドレスを表示
- OAuthクライアントJSONの検証・標準配置、DPAPI CurrentUserによるトークン暗号化、トークン自動更新、認証解除
- Gmail APIの`users.messages.send`を使った、UTF-8日本語対応のテストメール送信
- 共通通知候補からのWindows／Gmail独立配送と、同一取得のGmail候補を1通へまとめる本番送信
- 本番Gmail配送の導入前に成立した通知を送らない永続境界`GmailProductionDeliveryStartedAtUtc`
- Gmail本番送信の成功・失敗、試行回数、試行時刻、一時障害分類を候補ごとに状態保存
- Gmail一時障害を60分後以降の次回正常取得で1回だけ再試行し、初回と合わせて最大2回に制限
- Gmailの古い`InProgress`復旧、Quiet Hours中の試行抑止、段階・残量・利用期間による再試行期限切れ
- Gmailの無効化・認証失効後に過去通知を後送しない`GmailDeliveryEnabledSinceUtc`
- 現在より新しい`state.json`を変更せず起動中止し、旧版だけを明示的な段階migrationで更新
- Gmail 403を権限不足、API未有効化、未知の恒久拒否へ分類し、権限不足だけを再認証へ移行
- 一時的なGmail認証状態取得エラーでは配送境界を進めず、通知を回復後の配送対象として維持
- Windowsユーザー固有LocalAppDataの`instance.lock`を排他保持し、ログオンセッションをまたぐ二重起動を防止
- 状態画面へGmail通知設定、OAuth認証、認証アカウント、ntfyの未設定・設定済み・有効状態、Windows／Gmail／ntfy別の最終通知を表示
- CurrentUserのRunキーによる管理者権限不要のWindows自動起動、設定との起動時同期、設定画面のOS登録状態表示
- 取得単位JSONLの90日保持、破損行保持、追記との排他、保守後のobservedKeys再構築
- 履歴Readerを追記・保守と同じ排他へ統合し、破損行を読み飛ばして使用率推移を安全に取得
- 24時間／7日／30日／90日のFiveHour・Weekly使用率推移、欠測区間分割、Tooltip、最新点表示
- 90日履歴の単一非同期読込、期間切替のメモリ内抽出、1500点超の時系列bucket間引き、正常取得の即時反映
- 命名規則に一致する日付別ログだけを対象とする30日保持
- 起動時と前回試行から24時間後の非同期運用保守、および終了時Cancellation
- Release Version `0.5.3`をAssembly、状態画面、App Server `clientInfo.version`、配布物名へ一元反映
- `packages.lock.json`とlocked restore、Windows Release build/test、NuGet direct/transitive脆弱性ゲート
- win-x64 self-contained、非trim、非single-fileのZIPとSHA-256を手動Actions artifactとして生成

2026年8月4日にCodex CLI `0.145.0-alpha.18`で実アカウントを確認したところ、`limitId=codex`の`primary`に10080分・使用率35%の週間枠だけが存在し、`secondary=null`、`rateLimitResetCredits.availableCount=1`、300分枠は未観測でした。この場合、画面には「5時間枠：未観測」と表示し、10080分枠の長期通知が有効になります。300分枠は単体テストで対応済みですが、すべての環境で取得できるとは限りません。

`rateLimitResetCredits.availableCount`は、App Serverが返す「利用可能なrate-limit reset credit数」です。通常の周期的な利用枠リセットの回数や、「通常のリセットがあと何回あるか」を表す値ではありません。画面では「利用可能リセットクレジット数」と表示します。

実際のCodex利用枠通知メール、一時障害後の60分再試行、認証異常、通知禁止時間、再起動時復旧を実装済みです。再試行専用タイマーは使わず、補助確認、App Server更新、スリープ復帰、リセット後確認、手動確認などによる次の正常取得を契機にします。テストメール送信は引き続き本番の通知済み状態、`GmailDeliveryStatus`、試行回数、回復連番、利用枠履歴を変更しません。自動起動登録、履歴・ログ保守、および利用履歴グラフも実装済みです。通知別設定は`settings.json`へ保存します。リセット完了の使用率低下による補助判定は、非表示設定`ResetInferenceUsageDropPoints`として保持し、初期値は50ポイントです。

タスクトレイの「テスト通知」から、短期枠回復、早期警告、通常警告、最終警告、リセット完了、監視障害を個別に確認できます。テスト通知は本番の通知済み状態、回復連番、利用枠履歴を更新しません。

Codex App Serverの生成済みJSON Schemaは[`docs/codex-app-server-schema`](./docs/codex-app-server-schema)に保存しています。

Windowsでは、既定値`codex`をPATHとPATHEXTから`codex.exe`、`codex.cmd`、または`codex.bat`へ解決します。PATHで見つからない場合は、`%LOCALAPPDATA%\CodexUsageNotifier\settings.json`の`codexExecutablePath`へ実行ファイルの絶対パスを設定できます。WindowsApps配下の実体ファイルをコピーすることはありません。

## 設定画面

タスクトレイの「設定」、または状態画面の「設定を開く」から表示します。

- 通知閾値は1～100%
- 補助確認間隔は1～1440分
- 早期警告、通常警告、最終警告の残り時間は正の整数かつ `早期警告 > 通常警告 > 最終警告`
- 通知禁止時間は`HH:mm`形式で、日付をまたぐ範囲も指定可能
- Gmail送信先は、入力する場合だけメールアドレス形式を検証
- OAuth設定がない場合は「未設定（任意）」として扱い、標準配置先、簡易手順、操作できない理由、Windows通知が利用可能であることを表示
- 認証状態、認証済みアカウント、最終認証成功時刻、再認証要否、最終テスト送信結果を表示
- Gmail通知設定は認証済みかつ送信先が有効な場合だけ保存可能。Gmailを設定しないWindows-only運用でも一般設定を保存可能
- Windows自動起動の設定値とOS登録状態を別々に表示し、不一致・確認エラー・開発実行による登録不可を文字で案内

保存は一時ファイルへの書き込み後に置換します。保存成功後も通知済み状態と回復連番を維持し、新しい設定は次の正常取得から通知判定へ使用します。補助確認間隔とリセット確認タイマーは再起動なしで再設定します。保存直後の利用枠取得は行いません。

自動起動の変更では、先にWindows側を設定値へ同期してから設定ファイルを保存します。OS変更に失敗した場合は設定を保存せず、設定保存に失敗した場合は可能な範囲でOS状態を変更前へ戻します。

## 技術構成

```text
CodexUsageNotifier.sln
├─ src/
│  └─ CodexUsageNotifier/
│     ├─ Application/
│     │  ├─ Maintenance/
│     │  ├─ Monitoring/
│     │  ├─ Ntfy/
│     │  ├─ Notifications/
│     │  └─ Startup/
│     ├─ Domain/
│     │  ├─ Models/
│     │  └─ Services/
│     ├─ Infrastructure/
│     │  ├─ Codex/
│     │  ├─ Gmail/
│     │  ├─ Logging/
│     │  ├─ Ntfy/
│     │  ├─ Persistence/
│     │  ├─ Startup/
│     │  └─ WindowsNotifications/
│     ├─ Presentation/
│     │  ├─ Tray/
│     │  ├─ Views/
│     │  └─ ViewModels/
│     ├─ App.xaml
│     └─ appsettings.default.json
├─ tests/
│  └─ CodexUsageNotifier.Tests/
├─ docs/
├─ README.md
└─ SPEC.md
```

フォルダ構成は初期案です。責務の分離と単体テストのしやすさを維持できる範囲で、実装時に調整できます。

## 監視の流れ

```text
アプリ起動
   │
   ├─ ユーザー固有LocalAppDataのinstance.lockを排他取得
   ├─ 既存インスタンスあり：案内を表示して終了（状態・監視を変更しない）
   │
   ├─ state.jsonのSchemaVersionを検証
   ├─ 将来版：ファイルを変更せず案内を表示して終了
   ├─ settings.jsonを正としてWindows自動起動を同期
   ├─ UIとタスクトレイを初期化（自動起動時はトレイのみ）
   ├─ UsageMonitorを開始
   ├─ 履歴・ログ保守をバックグラウンドで期限判定
   │
   ├─ Codex App Serverを起動・初期化
   │
   ├─ 現在の利用枠を取得
   │
   ├─ 次回リセット時刻にタイマーを設定
   │
   └─ 1時間ごとの補助確認を開始
          │
          ▼
利用枠を再取得
   │
   ├─ すべての利用枠について利用枠別通知設定を解決
   ├─ FiveHourなど短期回復が有効な各枠
   │      ├─ 低下後の最小残量から1ポイント以上の回復を判定
   │      └─ 閾値以上ならresetsAtの有無に応じた期間IDで候補化
   │
   ├─ Weeklyなどの長期枠
   │      ├─ 120時間・75%以上の早期通知を判定
   │      ├─ 24時間・20%以上の通常通知を判定
   │      ├─ 6時間・10%以上の最終通知を判定
   │      ├─ resetsAtなしならリセット前通知を行わない
   │      └─ リセット時刻の前進、または設定閾値以上の使用率低下を確認
   │
   ├─ 同じ枠・期間・通知種別・段階についてチャネル別に送信済みか
   ├─ 通知禁止時間内なら保留（現在期間と一致し、24時間以内の場合だけ復元）
   └─ 条件成立かつ通知可能
          ├─ Windows候補を1件のバルーンへ集約
          ├─ 失敗時は5分間隔・最大3回再試行
          ├─ 本番Gmail配送開始境界以降の未送信候補を1通へ集約
          ├─ Gmail一時失敗は60分後以降の正常取得で1回だけ再試行
          ├─ 警告段階・短期残量・リセット期間が無効ならGmail再試行を期限切れ化
          └─ チャネル別の通知結果を状態保存
```

## 状態表示

初版の画面には、少なくとも次の情報を表示します。

- 5時間枠候補、または「5時間枠：未観測」
- 取得できたすべての利用枠のLimitId、Primary／Secondary、分類、期間
- 各枠の使用率、残量、次回リセット時刻、リセットまでの残り時間
- 各枠の通知設定の有効・無効と有効な通知種類
- `resetsAt`取得状態とリセットまでの残り時間
- 各枠で最後に送信した通知と最後のリセット完了判定理由
- 各枠の回復連番
- 次回リセット時刻
- 利用可能リセットクレジット数（`rateLimitResetCredits.availableCount`。通常の周期的リセット回数ではない）
- 最終取得時刻
- 監視状態
- Gmail通知の有効・無効、OAuth認証状態、認証済みアカウント
- Windows、Gmail、ntfyそれぞれの最後の通知結果
- 5時間枠と週間枠の使用率推移グラフ

使用率推移グラフは、既存の`usage-history.jsonl`を一度だけ非同期に読み込み、24時間、7日（既定）、30日、90日を画面上で切り替えます。縦軸は使用率0～100%固定で、5時間枠を緑の破線、週間枠を青の実線として表示します。Unknown枠はグラフ対象外です。観測間隔が補助確認間隔の2倍を超える区間は線を接続せず、未観測を0%として補完しません。マウスを合わせると取得時刻、使用率、残量、リセット時刻を確認できます。履歴がない場合、選択期間に点がない場合、または読み込みに失敗した場合も、状態画面と監視処理は継続します。

## データ保存先

設定、状態、履歴、ログは次の場所に保存します。

```text
%LOCALAPPDATA%\CodexUsageNotifier\
├─ instance.lock
├─ settings.json
├─ state.json
├─ usage-history.jsonl
├─ auth\
│  ├─ google-oauth-client.json
│  ├─ google-oauth-credentials.dat
│  └─ ntfy-topic.dat
└─ logs\
```

`google-oauth-client.json`は利用者がGoogle Cloud Consoleから取得したデスクトップアプリ設定です。トークンを含む`google-oauth-credentials.dat`と秘密ntfy Topicを含む`ntfy-topic.dat`は、スキーマバージョン付きの内容全体をWindows DPAPIの`CurrentUser`スコープで暗号化します。別のWindowsユーザーでは復号できず、アクセストークン、リフレッシュトークン、IDトークン、ntfy Topicを平文保存しません。これらのファイルはGit管理対象外です。

`state.json`はSchemaVersionを読み込み前に検証します。現在版と同じ場合は通常読込、古い対応済み版は1段階ずつmigrationし、現在版より新しい場合は元の内容・配置・更新日時を変更せずに起動を中止します。新しいアプリで作成した状態を保持したまま古いアプリへロールバックすると起動できない場合があります。状態ファイルを古い形式へ書き戻さず、新しいCodex Usage Notifierを使用してください。

同じWindowsユーザーでは`%LOCALAPPDATA%\CodexUsageNotifier\instance.lock`を`FileShare.None`で開いたハンドルを生存中保持し、複数ログオンセッションを含め1インスタンスだけを実行します。ファイルの存在ではなくOSの排他ハンドルを判定に使うため、異常終了後にファイルが残っても次回起動できます。2個目は「すでに起動しています」と表示して終了し、Codex App Server、監視、トレイ、Gmail、Windows通知、状態保存を開始しません。

## Windows自動起動と運用保守（Phase 5A）

自動起動は管理者権限を要求せず、現在ユーザーだけの次のRunキーへ登録します。

```text
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run
登録名: Codex Usage Notifier
登録値: "C:\...\CodexUsageNotifier.exe" --autostart
```

固定引数`--autostart`で手動起動と区別し、Windowsログイン時は状態画面を出さずタスクトレイへ常駐します。設定をOFFにすると同じ登録名だけを削除します。起動時は`settings.json`を正としてRegistryを同期し、失敗してもCodex利用枠監視は継続します。設定画面には「登録済み」「未登録」「不一致」「登録不可」「確認エラー」を表示します。

Visual Studioや通常の`dotnet run`による開発出力を永続登録しないため、`dotnet.exe`と、`publish`以外の`bin\Debug`／`bin\Release`配下からは登録を拒否します。配布用または`dotnet publish`で生成した`CodexUsageNotifier.exe`から設定してください。

利用履歴`usage-history.jsonl`は取得1回を1行として扱い、`CapturedAtUtc >= 現在UTC - HistoryRetentionDays`の正常行を保持します。破損行は削除せずログへ記録して保持します。一時ファイルへ保持行を書き、flush後に原子的に置換します。追記と保守は同じ排他を使うため、保守中の新しい履歴を失いません。保守後の新規枠判定も保持履歴から再構築するため、90日以上観測されなかったLimitId・Position・WindowDurationMinutesは再登場時に新規として検出します。

ログは`codex-usage-notifier-yyyyMMdd.log`へだけ保持期間を適用し、`現在日 - LogRetentionDays`より古い日付を削除します。当日・前日、形式違い、不正日付、利用者が作成した別名ログは削除しません。

保守はUsageMonitor開始後にバックグラウンドで起動し、初回または`state.json`の`LastMaintenanceAtUtc`から24時間以上経過した場合だけ実行します。履歴・ログの一方が失敗しても他方と利用枠監視を継続し、同じ失敗を短時間に繰り返さないため試行時刻を保存します。終了時はCancellationTokenで停止します。

保持日数は現在設定画面へ公開していません。変更する場合はアプリを終了し、`settings.json`の`historyRetentionDays`または`logRetentionDays`を7～3650の範囲で編集してください。範囲外はそれぞれ既定値90日／30日へ補正されます。

Windows側だけを確認・解除する場合は、タスクマネージャーの「スタートアップ アプリ」またはレジストリエディターの上記Runキーで`Codex Usage Notifier`を確認できます。通常は設定画面からOFFにしてください。

### Phase 5AのWindows手動確認

1. `dotnet publish`または配布用の`CodexUsageNotifier.exe`を起動します。
2. 設定画面で自動起動をONにして保存し、OS登録状態が「登録済み」になることを確認します。
3. レジストリエディターで上記Runキーの値が、対象exeの引用符付き絶対パスと固定`--autostart`引数になっていることを確認します。
4. アプリを終了してWindowsからサインアウトし、再ログインします。
5. 状態画面を表示せずタスクトレイへ1インスタンスだけ常駐し、ログでUsageMonitor開始を確認します。
6. 設定画面で自動起動をOFFにして保存し、Runキーの本アプリ登録だけが削除されることを確認します。
7. 履歴・ログ保守は本番データを加工せず、単体テストまたは別のテスト用LocalAppDataパスで、期限超過データだけが削除されることを確認します。

Windowsのサインアウト／再ログインを伴う確認は自動テストに含めません。自然な運用環境で上記手順を実施してください。

## CIと手動Release配布（Phase 5B）

既定Release Versionはルートの`Directory.Build.props`にある`VersionPrefix=0.5.3`を単一情報源とします。状態画面は`Version 0.5.3`を表示し、Codex App Serverの`initialize.clientInfo.version`もAssemblyのInformationalVersionから同じRelease Versionを取得します。手動Release workflowの入力値はAssembly/Product Version、配布物名、SHA-256ファイル名へ反映されます。

`.github/workflows/ci.yml`は`main`へのpush、pull request、手動実行でWindows Release buildと全テストを実行します。`.github/workflows/release-build.yml`は`workflow_dispatch`で厳密な`MAJOR.MINOR.PATCH`を受け取り、locked restore、ライセンス監査、Release build、全テスト、direct/transitive NuGet脆弱性確認を通過した場合だけ次を生成します。GitHub Releaseやタグは作成せず、Actions artifactとして14日保持します。

```text
CodexUsageNotifier-v0.5.3-win-x64.zip
CodexUsageNotifier-v0.5.3-win-x64.zip.sha256
```

publish方式は`win-x64`、`Release`、self-containedです。利用者による.NET Runtimeの別途導入を前提とせず、trimming、Single File、AOTは無効です。一般配布ZIPからPDBを除外します。ZIPにはpublishされた実行ファイル群に加え、`LICENSE`、`THIRD-PARTY-NOTICES.txt`、監査結果`licenses-audit.json`、および`licenses/nuget`と`licenses/dotnet`配下の配布対象ライセンス原文を含めます。`settings.json`、`state.json`、履歴、ログ、OAuthクライアント設定、DPAPI認証情報、テスト、ソース、`.git`は検査して除外します。コード署名、インストーラー、自動更新、正式アイコン、GitHub Release自動公開は未実装です。

`eng/Audit-Licenses.ps1`はアプリとテストのlock file、およびself-contained publishが使用するruntime packを監査します。配布依存のライセンスが未解決、許可一覧外、強いコピーレフトなどの要確認ライセンス、必須ライセンス／NOTICEファイル不足、または`THIRD-PARTY-NOTICES.txt`未反映の場合はCIとRelease生成を失敗させます。Release ZIP生成スクリプト自身も同じ監査を呼び出すため、手動生成で監査を迂回できません。

ローカルで同等の品質ゲートを確認する例：

```powershell
dotnet restore CodexUsageNotifier.sln --locked-mode
.\eng\Audit-Licenses.ps1
dotnet build CodexUsageNotifier.sln -c Release --no-restore -warnaserror
dotnet test CodexUsageNotifier.sln -c Release --no-build
.\eng\Test-NuGetVulnerabilities.ps1
```

### ZIPの配置と初回起動

1. ZIPと`.sha256`を同じフォルダへ保存し、`(Get-FileHash .\CodexUsageNotifier-v0.5.3-win-x64.zip -Algorithm SHA256).Hash`がSHA-256ファイルの64桁値と一致することを確認します。
2. ZIPを新しい空フォルダへ展開し、ダウンロード一時フォルダではなく、今後維持する安定したフォルダへ配置します。
3. `CodexUsageNotifier.exe`を手動起動し、状態画面のVersion、トレイ、利用枠取得、設定保存を確認します。
4. 自動起動が必要なら、配置先を確定した後に設定画面で有効にします。Runキーはexeの絶対パスを保持するため、一時フォルダから有効にしないでください。

別フォルダへ移動した場合は新しいexeを一度手動起動し、起動時同期または設定保存でRunキーが新しい絶対パスへ更新されたことを確認してください。

### ZIPアップグレード

1. タスクトレイからCodex Usage Notifierを終了します。
2. 新しいZIPのSHA-256を確認して展開します。
3. 既存の安定した配置フォルダのファイルを新しいpublish内容で置換します。
4. 新しいexeを手動起動し、状態ファイルのmigration、Version、Codex監視、Gmail認証状態を確認します。
5. 自動起動登録が現在のexeを指すことを設定画面で確認します。

`%LOCALAPPDATA%\CodexUsageNotifier`の設定、状態、履歴、ログ、OAuth認証情報はpublishフォルダとは別であり、通常アップグレードでは削除しません。新しいschemaの状態を古いアプリで開く場合はfuture schema保護により起動を拒否することがあります。

### Release smoke test

1. Actions artifactをダウンロードし、SHA-256を確認して新しい空フォルダへ展開します。`LICENSE`、`THIRD-PARTY-NOTICES.txt`、`licenses`フォルダが存在することも確認します。
2. exeを起動し、状態画面、Version、タスクトレイ、Codex App Server接続、利用枠取得、設定保存を確認します。
3. 同じWindowsユーザーの既存Gmail認証が維持され、Gmailテストメールを送信できることを確認します。
4. 自動起動を有効にし、Runキーが展開先exeを指すことを確認します。
5. `--autostart`ではMainWindowを表示せずトレイへ常駐することを確認します。
6. 2個目の起動が拒否され、状態や監視を変更しないことを確認します。
7. タスクトレイの「終了」で正常終了することを確認します。

Windowsサインアウト／再サインイン、実アカウントのCodex/Gmail通信、GitHub-hosted runner上のworkflowは人間による確認項目です。Phase 5BではGitHub Releaseの作成、タグpush、外部公開を行いません。

## 使用率推移グラフ（Phase 5D）

状態画面の利用枠カードと通知状態の間に、5時間枠と週間枠の使用率推移を表示します。既存の`usage-history.jsonl`だけをデータ源とし、保存形式、保持期間、通知判定、状態スキーマは変更しません。

- 24時間、7日、30日、90日を切り替え可能。既定は7日
- FiveHourは緑の破線、Weeklyは青の実線。Unknownは表示対象外
- Y軸は`UsedPercent`の0～100%固定で、残量表示へ反転しない
- 欠測時間が補助確認間隔の2倍を超える場合は線を分割し、欠測値を0%で補完しない
- 90日分を画面表示時に1回だけ非同期読込し、期間変更はメモリ内で処理
- 1系列1500点を超える場合は時間bucketごとの先頭・最小・最大・末尾を保持して間引く
- 正常取得した最新スナップショットは、同一時刻・同一分類の重複を除いて即時反映
- Tooltipで取得時刻、使用率、残量、次回リセット時刻を表示
- 履歴なし、選択期間のデータなし、読込失敗を明示し、監視と通知は継続

履歴の読み取りは`IUsageHistoryReader`へ分離し、JSONL追記・90日保守と同じ`SemaphoreSlim`で排他します。破損行は警告ログへ記録して読み飛ばし、ファイルを書き換えません。

## Gmail通知とGoogle認証

Gmail通知は任意機能です。OAuthクライアントが未設定でもエラーにはせず、Codex監視とWindows通知は通常どおり動作します。

現在はBring Your Own OAuth Client方式です。利用者自身のGoogle Cloudプロジェクトでデスクトップアプリ用OAuthクライアントを作成してください。アプリ内には8段階の簡易手順と、OAuth未設定で認証・テスト送信を利用できない理由を表示します。詳しい画面操作、Testing状態の注意、エラー別の対処は[「Gmail通知のためのGoogle OAuth設定」](./docs/gmail-oauth-setup.md)を参照してください。

### Google Cloud Consoleの準備

1. 利用者自身のGoogle Cloudプロジェクトを作成または選択します。
2. 「APIとサービス」からGmail APIを有効にします。
3. Google Auth PlatformでBrandingとAudienceを設定します。Testing中は認証に使うGoogleアカウントをテストユーザーへ追加します。
4. 「Clients」または「認証情報」でOAuthクライアントIDを作成し、アプリケーションの種類に「デスクトップアプリ」を選びます。
5. クライアントJSONをダウンロードします。リポジトリ内へ置かず、設定画面の「OAuthクライアント設定ファイルを選択」から登録します。

登録時はJSON形式、デスクトップアプリ用の必須項目、およびループバックリダイレクトを検証します。正常な場合だけ一時ファイルから次の標準配置先へ置換し、不正なファイルで既存設定を上書きしません。

```text
%LOCALAPPDATA%\CodexUsageNotifier\auth\google-oauth-client.json
```

### 要求するOAuthスコープ

| スコープ | 用途 |
|---|---|
| `https://www.googleapis.com/auth/gmail.send` | Gmail APIでメールを送信するため |
| `openid` | 認証したGoogleアカウントをOpenID Connectで識別するため |
| `email` | 設定画面とFromに使う認証済みメールアドレスを取得するため |

メール一覧、受信メール本文の読み取り、削除、Gmail設定変更、Google Drive、Google Contactsの権限は要求しません。Gmailの通常パスワードも取得・保存しません。

認証情報はWindows DPAPIの`CurrentUser`で暗号化して`%LOCALAPPDATA%\CodexUsageNotifier\auth\`へ保存し、Codex Usage Notifier開発者のサーバーへ送信しません。OAuthクライアントJSONと認証情報はGit管理対象外です。

### 認証、テスト送信、認証解除

1. 設定画面で有効なクライアントJSONを登録します。
2. 「Googleアカウントで認証する」を選び、システム既定ブラウザーで同意します。埋め込みブラウザーやDevice Code Flowは使用しません。
3. 認証成功後、認証済みアドレスが表示されます。送信先が空なら同じアドレスを初期入力しますが、別の有効なメールアドレスへ変更できます。
4. 「テストメール送信」を選び、PC、スマートフォン、またはタブレットで受信と通知を確認します。
5. 「認証解除」は確認後、Google側のトークン失効を可能な範囲で試み、ローカルの暗号化済み認証情報を削除して`GmailNotificationEnabled`を無効にします。Google側の失効に失敗しても、ローカル削除結果は別に表示します。

アクセストークンの通常の期限切れはGoogle公式クライアントでリフレッシュし、更新結果を同じDPAPIストアへ再保存します。`invalid_grant`、権限取消、Gmail APIの401、資格情報の破損・復号失敗では再認証を案内します。一時的なネットワーク障害では認証情報を削除しません。

テストメールはUTF-8のMIMEメッセージを生成し、Base64URL化してGmail APIの`users.messages.send`へ`userId=me`で送信します。SMTPは使用しません。テスト送信は本番の通知済み状態、配送状態、回復連番、利用枠履歴から完全に分離されています。

> [!IMPORTANT]
> テストメールは本番状態から独立しています。Codex利用枠通知のGmail配送、通知禁止時間、一時障害後の1回再試行も実装済みです。

### トラブルシューティング

- 「OAuthクライアント設定がありません」：Google Cloud Consoleからデスクトップアプリ用JSONを取得し、設定画面から登録します。
- JSONが拒否される：Webアプリ用ではなくデスクトップアプリ用であること、ファイルが破損していないことを確認します。
- ブラウザー認証が完了しない：ローカルループバック通信をファイアウォールが遮断していないか確認し、5分以内に同意を完了します。
- 403（`insufficientPermissions`等）：`gmail.send`権限不足として再認証を案内し、古い通知は自動再送しません。
- 403（`accessNotConfigured` / `serviceDisabled`）：再認証ではなく、対象Google CloudプロジェクトでGmail APIを有効にします。
- 理由不明の恒久403：自動再試行・自動再認証を行わず、Google Cloudまたはアカウントの設定を確認します。
- 一時的な認証状態取得エラー：認証失効とは扱わず、Gmail配送有効期間の境界を変更しません。明示的な未認証・権限失効から再認証した場合だけ新しい境界を開始します。
- 再認証が必要：Google側で権限が取り消されたかリフレッシュトークンが失効しています。「再認証」を実行します。
- 認証情報を復号できない：同じWindowsユーザーで実行しているか確認し、再認証します。

Google側のOAuth同意画面、実際のメール到着、および端末通知は環境依存のため、上記手順で実機確認します。

### 手動統合確認

実アカウントを使用する確認は自動テストへ含めません。次の順序でWindows実機上の統合動作を確認します。

1. Google Cloud Consoleで対象プロジェクトのGmail APIを有効にします。
2. OAuth同意画面を設定し、必要なら認証アカウントをテストユーザーへ追加します。
3. デスクトップアプリ用OAuthクライアントを作成します。
4. OAuthクライアントJSONをダウンロードします。
5. 設定画面からJSONを登録し、標準配置先と「読み込み済み」表示を確認します。
6. 「Googleアカウントで認証する」を選び、システム既定ブラウザーで認証します。
7. 同意画面の権限がGmail送信、`openid`、メールアドレスだけであることを確認します。
8. 設定画面へ認証済みメールアドレスと最終認証成功時刻が表示されることを確認します。
9. 自分のGmailアドレスを送信先にしてテストメールを送ります。
10. PC、スマートフォン、タブレットでメール到着と端末通知を確認します。
11. アプリを再起動し、同じWindowsユーザーで認証状態が維持されることを確認します。
12. アクセストークン期限切れまたは検証用の時間経過後も、再認証なしでテスト送信できることを確認します。
13. Googleアカウントの「サードパーティ製アプリとサービス」から本アプリの権限を取り消します。
14. 次のテスト送信で再認証必要状態が表示されることを確認します。
15. 再認証後にテストメールを再送できることを確認します。
16. 「認証解除」を実行し、結果表示、Gmail通知設定の無効化、テスト送信不可を確認します。

## Gmail本番通知

`RateLimitNotificationPolicy`が生成した同じ通知候補をWindowsとGmailで共有し、配送状態だけをチャネル別に評価します。Windowsが成功済みでGmailが未送信ならGmailだけを送り、その逆ならWindowsだけを送ります。一方の失敗によって、もう一方の成功済みチャネルへ重複送信しません。

本番Gmail配送対応版の初回起動時に、`state.json`へ`GmailProductionDeliveryStartedAtUtc`をUTCで保存します。さらに現在の配送有効期間の開始を`GmailDeliveryEnabledSinceUtc`として保存し、Gmail通知をfalseからtrueへ変更したとき、および再認証必要状態から認証へ成功したときに更新します。本番Gmail配送は、保存済み通知状態の`ConditionMetAtUtc`が両方の境界以上の候補だけを対象にします。これにより、本番配送有効化前、Gmail無効期間、認証失効・認証解除期間の通知を後から一括送信しません。各境界は再起動後も維持され、Windows配送状態には影響しません。

本番Gmail配送には、Gmail通知が有効、認証情報が利用可能、送信先が有効、開始境界以降、Gmail未試行、共通通知禁止時間外という条件をすべて適用します。同じ取得で複数候補が成立した場合は、次のように1通へ集約します。

```text
件名（1件）: Codex Usage Notifier: 週間枠のリセットが近づいています
件名（複数）: Codex Usage Notifier: 3件のお知らせ

[1] 短期枠が回復しました
通知種別: ShortWindowRecovered
LimitId: codex
位置: Primary
分類: FiveHour
期間: 300分
短期枠の残量: 99%
週間枠の残量: 63%

[2] 週間枠のリセットが近づいています
通知段階: Standard
LimitId: codex
位置: Secondary
分類: Weekly
期間: 10080分
残量: 42%
```

候補を1通へまとめても、`GmailDeliveryStatus`、`GmailAttemptCount`、`GmailLastAttemptedAtUtc`、`GmailNextRetryAtUtc`は候補ごとに保存します。新規候補と再試行候補を同じ取得で1通へまとめた場合も、新規は1回目、再試行は2回目として個別に記録します。成功時は含まれる全候補を`Succeeded`とし、`WindowsDeliveryStatus`は変更しません。`ResetTimeAdvanced`は確定理由として、`UsageDropInference`は使用率低下からの推定であることが分かる文面にします。未使用分が次の期間へ繰り越されるか、または消滅するかは確認できていないため、本文で断定しません。

一時的なネットワーク障害、タイムアウト、Gmail API 429・5xxは、初回失敗の60分後を`GmailNextRetryAtUtc`へ保存し、その時刻以降の次回正常取得で1回だけ再試行します。合計試行回数は最大2回で、2回目の失敗後は`GmailNextRetryAtUtc=null`とします。専用の短時間再試行タイマーは追加しません。`invalid_grant`、401、権限取消、リフレッシュトークン失効は再認証必要状態へ移行し、不正な送信先、OAuth設定不備、API未有効化、恒久的な403は自動再試行しません。

通知禁止時間中はGmailの初回送信と再試行を行わず、試行回数も増やしません。終了後の最初の正常取得で現在も有効な候補だけを送ります。Early／Standard／Finalは現在の段階が進んだ場合、短期回復は残量が閾値未満へ戻った場合、リセット完了は現在の期間IDが変わった場合に`Expired`とします。送信結果を確認できない`InProgress`が60分以上残った場合は、試行回数を巻き戻さず、最大2回の範囲で再試行可能状態へ戻します。

### Gmail本番通知の手動確認

実際の利用枠を無理に消費せず、実Googleアカウントでは自然に成立した候補で確認します。本番アプリに偽の候補を生成する機能は追加していません。集約、失敗、再試行、期限切れはテストダブルを使用した単体テストで確認します。

1. 上記の手順でGoogle認証とテストメール送信を完了します。
2. 設定画面で有効な送信先を指定し、Gmail通知を有効にして保存します。
3. `state.json`に`GmailProductionDeliveryStartedAtUtc`が保存され、再起動後も同じ値であることを確認します。
4. 境界後に自然に成立した通知候補でGmailが1通届くことを確認します。
5. WindowsとGmailを両方有効にし、同じ候補が両方のチャネルへ1回ずつ届くことを確認します。
6. Windowsだけを無効にし、Gmailだけが届くことを確認します。
7. 複数候補の安全な再現は単体テストで行い、1通へ集約されることを確認します。
8. 次回取得で成功済み候補が再送されないことを確認します。
9. 通知禁止時間中は送信されず、終了後の再取得時に有効条件を再評価することを確認します。
10. 自然な一時障害が発生した場合は、初回失敗から60分後以降の正常取得で1回だけ再試行されることをログと`state.json`で確認します。この自然条件を意図的に発生させることは公開前確認の完了条件には含めません。

## スマホ通知（匿名ntfy）

ntfyの公開サービス `https://ntfy.sh/` を利用し、アカウントを作らずにAndroidまたはiPhoneへ通知できます。Gmailと同様に任意機能であり、設定しなくてもWindows通知は継続します。セルフホストサーバー、ntfyアカウント、アクセストークン認証には現在対応していません。

設定画面の「スマホ通知（ntfy）」で次の順に設定します。

1. [ntfy公式サイト](https://ntfy.sh/)から端末用アプリをインストールする。
2. 「生成」で推測困難な秘密Topicを作り、必要な場合だけ表示またはコピーする。
3. 端末のntfyアプリで、サーバー`ntfy.sh`の生成済みTopicを購読する。Androidでは購読用ディープリンクをコピーし、端末へ安全な方法で渡せます。
4. テスト通知を送信して端末で受信を確認し、「スマホ通知を有効にする」を保存する。

テスト成功はntfy.shがHTTP要求を受理したことを表し、端末での表示やプッシュ受信を保証するものではありません。端末側の通知権限、省電力設定、購読Topicも確認してください。

Topicは160ビットの暗号学的乱数から生成し、`%LOCALAPPDATA%\CodexUsageNotifier\auth\ntfy-topic.dat`へWindows DPAPI `CurrentUser`で暗号化して保存します。`settings.json`、`state.json`、ログ、Git、Release ZIPには平文Topicを保存しません。Topicを知る人は通知を購読できるため、パスワードと同様に扱ってください。再生成すると旧Topic向けの保留・再試行は失効し、新しいTopicを購読してテスト後に通知を有効化する必要があります。

送信する情報は利用枠の通知種別・段階、残量、次回リセット、LimitId、Position、Classification、期間、条件成立時刻、リセット完了判定理由です。複数候補を集約する場合、本文先頭では週間枠の次回リセットを優先し、詳細には候補ごとの次回リセットを表示します。Codexのプロンプト、会話、ソースコード、OAuth情報は送信しません。HTTP要求はTopicをURLに含めず、`https://ntfy.sh/`へJSONでPOSTします。

Windows、Gmail、ntfyは独立した配送チャネルです。共通の通知禁止時間中はntfyも保留し、解除後の正常取得で条件を再判定します。一時的なネットワーク障害、タイムアウト、HTTP 408／429／5xxだけを5分後以降の正常監視で1回再試行します。専用の短時間タイマーは追加しません。その他の4xxや不正Topicは恒久失敗として自動再試行しません。通知候補が複数ある場合は1件のntfy通知へ集約します。

スマホ通知の詳しい操作と確認項目は[匿名ntfyスマホ通知の設定](./docs/ntfy-setup.md)を参照してください。

実端末では、自然に成立した短期枠回復、週間枠のEarly／Standard／Final／リセット完了、および監視障害について、通知タイトル、週間枠残量、次回リセット日時と、通知を開いた後の詳細を確認します。Quiet Hours、Topic再生成、通知無効化も端末で確認します。実際の利用枠を消費して通知を意図的に発生させることは完了条件に含めません。

## エラー処理

Codex App Serverとの通信に失敗した場合は、自動的に再接続します。

- 1回目・2回目の失敗：ログに記録して再試行
- 3回連続失敗：Windows通知を表示
- 復旧時：失敗回数をリセット
- Gmailテスト送信失敗：安全な概要を設定画面とログに記録し、認証失効時は再認証を案内
- Gmail本番通知の一時失敗：60分後以降の正常取得で1回だけ再試行
- Gmail本番通知の認証失効：過去通知を再送対象へ戻さず、再認証後の新しい配送期間を開始
- 自動起動同期失敗：設定画面とログへ不一致または安全な理由を表示し、利用枠監視は継続
- 履歴・ログ保守失敗：失敗した保守をログへ記録し、App Server監視と通知を継続
- アプリ全体は可能な限り継続動作

## 初版に含む通知機能

- App Serverが返す任意の利用枠の観測・分類・利用枠別通知設定
- 短期枠の回復通知
- 長期枠の早期・通常・最終リセット前通知
- 長期枠の再取得確認後のリセット完了通知
- 通知禁止時間中の保留と終了後の再判定
- 利用枠・リセット期間・通知種別・通知段階による重複通知防止
- 本番状態を変更しないWindowsテスト通知
- 本番状態を変更しないGmail APIテストメール
- 共通候補を使用するWindows／Gmail独立配送
- 同一取得の複数Gmail候補を1通へ集約する本番通知
- Gmail一時障害の60分後1回再試行、再起動復旧、Quiet Hours再評価

## 初版に含めない機能

- バックログの自動取得
- Codexへの作業の自動投入
- Codex作業の完了判定
- GitHub Issueや`BACKLOG.md`の自動更新
- 複数PC間の設定同期
- Windowsサービス化
- インストーラー、MSIX、MSI、ClickOnce、コード署名
- GitHub Release自動作成、タグ自動push、自動アップデート
- Single File、trimming、AOT

短期枠回復通知、長期枠のリセット前通知・リセット完了通知は初版とPhase 3の実装対象であり、複数枠・回復連番・Windowsテスト通知はPhase 3.1、設定画面はPhase 4A、Google OAuthとGmail APIテストメールはPhase 4B、本番の利用枠通知メールはPhase 4C-1、一時障害後の再試行と再起動復旧はPhase 4C-2、自動起動と履歴・ログ保守はPhase 5A、手動配布ZIPとCIはPhase 5B、使用率推移グラフはPhase 5Dで実装しています。

## 将来構想

将来は、利用枠の回復を契機に、バックログから安全に作業を選び、Codexへ自動投入する仕組みを検討します。

```text
利用枠が回復
   │
   ▼
実行可能なバックログを抽出
   │
   ▼
安全条件と依存関係を確認
   │
   ▼
Codexへ作業を投入
   │
   ▼
ビルド・テスト・差分を検証
   │
   ├─ 成功：バックログを完了へ更新
   └─ 失敗：作業を停止し、人間へ通知
```

この機能では、誤実行や無制限な変更を防ぐため、対象リポジトリ、許可コマンド、変更可能範囲、テスト条件、最大使用量などを別途仕様化します。

## 開発方針

- 初版は段階的に実装する
- 各段階でビルドとテストが通る状態を維持する
- UIと外部サービスをインターフェースで分離する
- 認証情報や個人情報をGitへコミットしない
- 各クラス、メソッド、プロパティに日本語コメントを付ける
- 通知判定、重複防止、禁止時間、再試行処理には単体テストを付ける

## ライセンス

Codex Usage Notifierの自作ソースコードとバイナリは、[MIT License](./LICENSE)で無償公開・配布します。ソースリポジトリとRelease ZIPの双方に、著作権表示を含むMIT License全文を同梱します。

本ソフトにはGoogle API Client Libraries、MimeKit、Microsoft .NET関連などの第三者ソフトウェアが含まれます。第三者コンポーネントには各著作権者のライセンスが適用され、Codex Usage Notifier本体のMIT Licenseがそれらを上書きすることはありません。コンポーネント、バージョン、配布有無、ライセンス、および一次情報は[THIRD-PARTY-NOTICES.txt](./THIRD-PARTY-NOTICES.txt)を確認してください。Release ZIPには、監査対象の各NuGetパッケージと.NET runtime packから取得したライセンス／NOTICE原文も`licenses`配下へ同梱します。

現在の直接依存、推移依存、およびwin-x64 self-contained runtimeに、GPL、LGPL、AGPLなど初版配布を阻害する未解決の強いコピーレフト依存は確認されていません。依存更新時はlock fileとruntime packに対するライセンス監査を必須とし、Unknownまたは要レビューのライセンスが残る場合はReleaseを作成しません。

## 推奨実装順

1. WPF・タスクトレイ・DI・ログ・テストのひな型
2. Codex App Serverの起動とJSON-RPC通信
3. 利用枠の取得と画面表示
4. 通知判定と重複防止
5. Windows通知
6. スリープ復帰と自動再接続
7. Gmail API・OAuth認証・テスト送信（Phase 4B、実装済み）
8. Gmail本番通知配送とチャネル別状態保存（Phase 4C-1、実装済み）
9. Gmail本番通知の自動再試行（Phase 4C-2、実装済み）
10. 自動起動と初回設定（Phase 5A、実装済み）
11. 履歴・ログ保存と保守処理（Phase 5A、実装済み）
12. 配布用ビルドとCI（Phase 5B、実装済み）
13. 使用率推移グラフ（Phase 5D、実装済み）

## 公式資料

- OpenAI Codex App Server  
  https://developers.openai.com/codex/app-server
- Gmail API: Create and send email messages  
  https://developers.google.com/workspace/gmail/api/guides/sending
- Google OAuth 2.0 for installed applications  
  https://developers.google.com/identity/protocols/oauth2/native-app
- Google API Client Library for .NET: OAuth 2.0  
  https://developers.google.com/api-client-library/dotnet/guide/aaa_oauth

詳細な要件と受け入れ条件は [SPEC.md](./SPEC.md) を参照してください。
