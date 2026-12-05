# IMESign

GitHubリポジトリ：[kani-oss/IMESign](https://github.com/kani-oss/IMESign)

Windowsの文字入力で、Microsoft IMEが日本語入力（ON）か英数入力（OFF）かを画像で短時間表示する常駐アプリです。入力欄へのフォーカス、入力中のIME切替、IME状態を取得できるアプリへの切替を表示契機にできます。

## 開発目的

IMEの状態表示が見えにくい場面で、入力中の状態を画面上で確認しやすくすることを目的としています。文字やカーソルの色は変更しません。

## 主な機能

- IME ON/OFFを透過PNGで一時表示
- 表示サイズ（16/32/48/64 DIP）、表示時間、表示契機の設定
- ON/OFFそれぞれの標準画像、またはユーザー指定PNGの利用
- Windowsサインイン時の自動起動設定
- タスクトレイからの設定、表示機能の切替、終了

## 対応環境と制約

- 対応OS：Windows 11
- 対応IME：Microsoft IME
- 動作環境：Windows x64と.NET 10 Desktop Runtime。自己完結型で発行した場合は.NETランタイムの別途導入は不要です。
- 一部のWindowsアプリケーションで動作を確認しています。汎用的なWindows APIとUI Automationを使用しますが、アプリケーションによってIME状態や入力欄の情報を取得できず、動作しない、または動作がおかしい場合があります。
- Microsoft ExcelとWordは実機未検証です。
- Version 1.0ではすべてのアプリケーションへの対応を保証しません。IME状態を取得できない場合は誤表示を避けるため表示しません。

## 入手とインストール

Windows x64向けの配布ZIPを任意のフォルダーへ展開し、`IMESign.exe`を起動してください。ソースから発行する場合は、下記の手順を使います。設定はユーザー単位のAppData配下に保存されます。

## 起動・終了

IMESignは起動後タスクトレイに常駐し、メインウィンドウは表示しません。タスクトレイアイコンを右クリックし、「終了」を選ぶと終了します。

## アンインストール

1. 自動起動を有効にしている場合は、設定画面で「Windows起動時に実行」をオフにして保存します。
2. タスクトレイメニューからIMESignを終了します。
3. 展開した`IMESign.exe`を含むフォルダーを削除します。
4. 設定も削除する場合は、エクスプローラーのアドレス欄に`%APPDATA%\IMESign`を入力して、そのフォルダーを削除します。

## SmartScreen

配布EXEはコード署名されていないため、Windows SmartScreenが警告を表示することがあります。実行する場合は、[このリポジトリ](https://github.com/kani-oss/IMESign)から入手したファイルであることと、GitHub Releaseに記載されたSHA-256が一致することを確認してください。入手元やハッシュを確認できない場合は実行しないでください。

## 設定

タスクトレイの「設定」から変更します。保存すると設定が反映され、キャンセル、ウィンドウ右上の×、Escapeでは変更が破棄されます。

- 初期サイズは32 DIP、初期表示時間は1秒です。
- 「Windows起動時に実行」は設定画面で切り替えます。
- ON/OFF画像にはPNGファイルを指定できます。未指定または読み込み失敗時は同梱画像を使います。
- ユーザー画像は設定に保存されたファイルパスから読み込みます。画像ファイルを移動・削除すると標準画像に切り替わる場合があります。

## ビルド

Windowsと.NET 10 SDKが必要です。依存パッケージは追加しておらず、NuGet設定は公式nuget.orgのみを指定しています。

```powershell
dotnet restore .\IMESign.slnx --configfile .\NuGet.Config
dotnet build .\IMESign.slnx --no-restore
```

ソリューションには製品、単体テスト、IMEプローブ、アイコン生成、画像検証、配布パッケージ作成の6プロジェクトが含まれます。.NET Analyzersは通常のビルドで実行されます。

自己完結型のWindows x64発行物を作る場合は、ランタイムIDを指定して復元してから発行します。

```powershell
dotnet restore .\IMESign.csproj --runtime win-x64 --configfile .\NuGet.Config
dotnet publish .\IMESign.csproj --configuration Release --runtime win-x64 --self-contained true --no-restore `
  -p:PublishSingleFile=true `
  -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:PublishTrimmed=false `
  -p:DebugSymbols=false `
  -p:DebugType=None `
  -o .\publish\win-x64
```

発行フォルダーには`IMESign.exe`が1つだけ生成され、.NET Desktop Runtimeの事前導入は不要です。WPF互換性のためトリミングは無効です。配布サイズを抑えるため単一ファイル圧縮を有効にしています。起動時にアセンブリを解凍するため環境によって起動時間やメモリ使用量に影響する場合があります。PDBファイルは発行しません。SDKのsingle-file hostに残るPEデバッグ参照は配布用コピーで除去し、その前後でファイル長が変わらず、差分がPEデバッグ情報の領域だけに限定されることをパッケージングツールで検証します。

```powershell
dotnet run --no-restore --project .\validation\Packaging\Packaging.csproj --configuration Release -- `
  .\publish\win-x64 .\publish\release-v1.0.0
```

配布ツールは配布用コピーからPEデバッグディレクトリとその参照データを除去し、`publish\release-v1.0.0\IMESign-v1.0.0-win-x64`にEXE、プロジェクトの`LICENSE`、.NETのライセンスと第三者通知、Windows SDKのライセンスと第三者通知を作成し、同階層に`IMESign-v1.0.0-win-x64.zip`を作ります。PE後処理で変更されるのはデバッグ情報の領域だけで、単一ファイルバンドル本体の他のバイトが保持されたことも検査します。発行元EXEは変更せず、出力先がすでに存在するときは上書きしません。

## 自動テスト

単体テストは.NET標準のコンソールアプリケーションとして実行します。

```powershell
dotnet build .\tests\IMESign.UnitTests\IMESign.UnitTests.csproj --no-restore
dotnet run --no-build --no-restore --project .\tests\IMESign.UnitTests\IMESign.UnitTests.csproj
```

`dotnet test`ではなく、上記の`dotnet run`で表示される成功件数を確認してください。

## 検証ツールと診断ログ

通常利用では詳細診断ログを出力しません。開発者が明示してビルドした場合だけ有効になります。

```powershell
dotnet build .\IMESign.csproj --configuration Debug --no-restore -p:IMESignEnableDiagnostics=true
```

診断ログはユーザーのローカルデータ領域に保存されます。診断時にも入力内容、キー入力履歴、クリップボード、ウィンドウタイトルを記録しません。IMEプローブを使う場合は`validation/ImeProbe`の説明とソースを確認し、ログを公開する前に個人情報が含まれていないことを確認してください。

## リソース

状態表示画像は`Assets/ImeOn.png`と`Assets/ImeOff.png`、アプリケーションアイコンは`Assets/IMESign.ico`です。ICOの元図形と生成手順は`validation/IconGenerator`にあります。

## プライバシーとセキュリティ

IMESignはネットワーク通信やテレメトリを行わず、入力文字、キー入力履歴、クリップボード内容を読み取り・保存しません。IME状態の取得に必要な前面ウィンドウ、フォーカス、UI Automationのコントロール情報だけを参照します。設定はローカルのユーザー領域に保存します。

## ライセンス

ソースコードと同梱画像（`ImeOn.png`、`ImeOff.png`、`IMESign.ico`）は[MITライセンス](LICENSE)で提供します（Copyright (c) 2026 kani-oss）。PNGはCodex生成後にユーザーが編集し、ICOはプロジェクト内のベクター図形から生成しました。第三者の画像・フォントファイルは含みません。Codex出力の利用者による所有は適用法令と[OpenAI利用規約](https://openai.com/policies/terms-of-use/)に従い、生成物の一意性は保証されません。

## 不具合報告・改善提案

不具合報告や改善提案には、[GitHubリポジトリ](https://github.com/kani-oss/IMESign)のIssuesを利用してください。Windowsのバージョン、IME、再現手順、期待した結果と実際の結果を記載し、入力内容や個人情報、未確認の診断ログを投稿しないでください。脆弱性の詳細は公開Issueへ投稿せず、[セキュリティ方針](SECURITY.md)を確認してください。

## 開発ドキュメント

- [仕様](SPEC.md)
- [開発ルール](AGENTS.md)
- [変更履歴](CHANGELOG.md)
- [貢献ガイド](CONTRIBUTING.md)
- [セキュリティ報告方針](SECURITY.md)
