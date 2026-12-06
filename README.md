# IMESign v1.0.1

GitHubリポジトリ：[kani-oss/IMESign](https://github.com/kani-oss/IMESign)

Windows 11の日本語入力で、IMEが日本語入力（ON）か英数入力（OFF）かを画像で短時間表示する常駐アプリです。入力欄へのフォーカス、IME状態の切替、前面ウィンドウの切替を表示契機にできます。

## v1.0.1 配布版

| 配布版 | ZIP | サイズ | SHA-256 | ランタイム |
| --- | --- | ---: | --- | --- |
| 通常版 | `IMESign-v1.0.1-win-x64.zip` | 75,874,695 bytes（約75.9MB） | `8E92792D582B299CCB0C3BA7C210BECF169E35C7F789FE54048E8167BB8B79CF` | .NET 10 Desktop Runtime同梱 |
| 軽量版 | `IMESign-v1.0.1-win-x64-lite.zip` | 715,604 bytes（約716KB） | `57B3D7AE9C16A2DD413DB8216E80898EA6686BE67AFD83B68F2EABFC8C71721E` | .NET 10 Desktop Runtime（x64）の事前導入が必要 |

入手したZIPは展開前にSHA-256を確認してください。

## 開発目的

IMEの状態表示が見えにくい場面で、入力中の状態を画面上で確認しやすくすることを目的としています。文字やカーソルの色は変更しません。

## 主な機能

- IME ON/OFFを透過PNGで一時表示
- 表示サイズ（16/32/48/64 DIP）、表示時間、表示契機の設定
- ON/OFFそれぞれの標準画像、またはユーザー指定PNGの利用
- Windowsサインイン時の自動起動設定
- タスクトレイからの設定、表示機能の切替、終了
- 入力欄への移動やIME状態の切替に素早く反応
- 文字入力欄でない場面や状態が変わっていない場合の不要表示を抑制

## 対応環境と制約

- 対応OS：Windows 11
- 対象IME：Windows 11で利用できる日本語IME（実機確認した構成を基準）
- 動作環境：Windows x64と.NET 10 Desktop Runtime。自己完結型で発行した場合は.NETランタイムの別途導入は不要です。
- 入力欄やIME状態の情報を取得できない場合、誤表示を避けるため画像を表示しないことがあります。
- 同じウィンドウ内の入力欄によっては、移動を区別できず画像が表示されない場合があります。
- Windows 11と日本語IMEを基準に検証しています。すべてのアプリケーションやIMEでの動作を保証するものではありません。

## 入手とインストール

Windows x64向けの配布ZIPを任意のフォルダーへ展開し、`IMESign.exe`を起動してください。設定はユーザー単位のAppData配下に保存されます。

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

## 開発者向け

Windowsと.NET 10 SDKが必要です。依存パッケージは追加していません。

```powershell
dotnet restore .\IMESign.slnx --configfile .\NuGet.Config
dotnet build .\IMESign.slnx --no-restore
```

単体テストは独自のコンソールランナーで実行します。

```powershell
dotnet run --no-build --no-restore --project .\tests\IMESign.UnitTests\IMESign.UnitTests.csproj
```

## プライバシーとセキュリティ

IMESignはネットワーク通信やテレメトリを行わず、入力文字、キー入力履歴、クリップボード内容を読み取り・保存しません。標準配布版は詳細診断ログを出力しません。設定はローカルのユーザー領域に保存します。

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
