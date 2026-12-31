# DailyAppGPU

Chrome、Discord、Microsoft Edge、ChatGPT の優先 GPU をまとめて設定する Windows 用ツールです。ゲームや機械学習用に外部 GPU のメモリを空けておきたいとき、対象アプリの描画に内蔵 GPU を指定できます。CPU 描画で起動する機能もあります。

**[Windows x64 版をダウンロード](https://github.com/Masaki0127/DailyAppGPU/releases/latest/download/DailyAppGPU.exe)**　·　[リリース一覧](https://github.com/Masaki0127/DailyAppGPU/releases)　·　[SHA-256](https://github.com/Masaki0127/DailyAppGPU/releases/latest/download/SHA256SUMS.txt)

Windows 11 x64、.NET Framework 4.8 以降を想定しています。EXE は未署名です。通常のユーザー権限で実行してください。起動しただけでは GPU 設定の変更やタスク登録は行いません。

| GPU の自動設定 | CPU 描画で起動 |
| --- | --- |
| ![GPU の選択画面](docs/setup.png) | ![CPU 描画の起動画面](docs/cpu.png) |

## 優先 GPU を自動設定する

1. `DailyAppGPU.exe` を開き、**GPU の自動設定**で割り当て先の GPU を選びます。内蔵 GPU を使う場合は、表示された機種名を確認してください。
2. **自動設定を開始**を押して、対象と保存先を確認します。優先 GPU が未指定のアプリだけが変更されます。
3. 対象アプリを終了して起動し直します。自動設定はサインイン時とサインイン中の 1 時間ごとに再確認されます。新しいバージョンの Discord などをすぐ検出したいときは **今すぐ確認** を押します。

対象は標準のインストール先にある Google Chrome、Microsoft Edge、Discord 安定版、および対応する Microsoft Store 版 ChatGPT です。Discord はバージョン番号が最も新しい有効なフォルダーを選びます。既存の GPU 指定は維持します。ゲーム、Python、機械学習フレームワーク、WebView2 などの設定には触れません。

- **一時停止** で自動確認を止め、**再開** で再度有効にできます。停止中も割り当ては残ります。
- **解除** でタスクを削除し、ツールが設定した値のうち現在も一致するものだけを復元します。割り当て先を変えるときは、一度解除してから選び直してください。
- Windows 上で区別できる有効な PCI GPU が 2 台以上必要です。個別 GPU の指定には Windows の公開仕様として保証されていない設定形式を使用しています。Windows の更新やアプリ独自の GPU 選択により、指定が反映されない場合があります。状態表示の「指定済み」は登録内容を示します。実際の処理はタスク マネージャーの「GPU エンジン」で確認してください。

## CPU 描画で起動する

1. 対象アプリを通知領域やバックグラウンドも含めて終了します。ツールが作業中のアプリを強制終了することはありません。
2. **CPU 描画で起動** タブでアプリを選びます。今回だけ使う場合は **CPU 描画で起動**、次回からも使う場合は **ショートカットを作成** を押します。
3. 作成したデスクトップの **(CPU)** ショートカットから起動すると、毎回 `--disable-gpu` を渡します。終了後に通常のアイコンから開くと従来の設定に戻ります。

この機能は起動時にソフトウェア描画を要求します。Windows の GPU 設定や既存のショートカットはそのままです。GPU の自動設定を有効にしなくても利用できます。CPU 負荷が高くなることがあり、画面合成や動画処理などで GPU 使用量が残る場合があります。

| アプリ | 確認方法・対応状況 |
| --- | --- |
| Chrome | `chrome://gpu` の Graphics Feature Status を確認してください。 |
| Edge | `edge://gpu` の同じ項目で確認できます。 |
| Discord、ChatGPT | 試験対応です。アプリ側の処理により起動オプションが無視される場合があります。 |

## 変更内容と削除方法

- 設定は現在のユーザーの `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` にある対象アプリの値だけです。
- 自動設定を開始すると、Windows タスク スケジューラに `DailyAppGPU-<ユーザー名>` を登録します。ユーザーがサインインしている間だけ通常権限で実行し、スリープ中の PC を起こしません。ツールを常駐させる必要はありません。
- 自動設定の開始または CPU 用ショートカットの作成時に、EXE を `%LOCALAPPDATA%\DailyAppGPU` にコピーします。自動設定の復元履歴は同じ場所の `Managed-preferences.json` に保存します。旧 PowerShell 版のタスクがある場合は既存のタスクを管理し、二重登録を防ぎます。
- 削除するときはまず **解除** を実行してください。続いて管理画面を閉じ、作成した CPU 用ショートカット、上記の保存先にある本ツールのファイル、ダウンロードした EXE を削除します。手動で変更した GPU 設定は維持されます。

## ダウンロードの確認

リリースの EXE と `SHA256SUMS.txt` を同じフォルダーに保存し、そのフォルダーで PowerShell を開いて次のコマンドを実行します。一致すれば `True` と表示されます。

```powershell
(Get-FileHash .\DailyAppGPU.exe -Algorithm SHA256).Hash -eq ((Get-Content .\SHA256SUMS.txt -First 1) -split ' ')[0]
```

## ソースからビルドする

リポジトリのルートで以下を実行します。Windows 標準の .NET Framework 4.x の 64 ビット C# コンパイラーと WPF を使用し、外部パッケージの取得は行いません。

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\build.ps1 -Test
```

`bin\DailyAppGPU.exe` と `bin\SHA256SUMS.txt` が作成されます。テストは専用の一時レジストリキーとテストディレクトリを使用し、実際の GPU 割り当てやタスクを変更しません。コンパイラーが生成する識別子や時刻により、再ビルドした EXE のハッシュは配布物と異なる場合があります。
