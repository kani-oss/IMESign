# IMESign 開発ルール

## 作業範囲
- 対象はこのリポジトリのIMESignプロジェクトのみとする。
- 仕様変更が必要な場合は作業を止めて確認し、承認後に `SPEC.md` を更新する。
- 重大な技術的問題、外部ライブラリの追加、管理者権限やOS全体の設定変更が必要な場合は作業を止めて確認する。
- 検証用プログラムの作成・実行は事前承認不要。実機確認でユーザー自身による操作が必要な場合は、Computer Useで操作せず、具体的な手順と期待結果を提示してユーザーの手動確認を待つ。
- Computer Useによるデスクトップ操作は原則行わない。ユーザーが明示的に依頼した場合に限り検討する。
- このリポジトリ専用の `NuGet.Config` はルートに置き、公式 `nuget.org` のみをパッケージソースとして使う。ユーザー領域・共通設定・サンドボックス設定は変更しない。
- Gitコミット、リモートへのpush、外部公開は明示的な依頼があるまで行わない。
- 既存のユーザー変更を無断で破棄しない。製品コードに個人情報や環境固有の絶対パスを含めない。

## 実装方針
- C# / .NET 10 / WPFを使用し、外部依存は最小限にする。
- イベント駆動を優先し、待機時のCPU・メモリ消費を抑える。
- テスト可能なロジックとWindows API依存部分を分離する。
- Windows API、ネイティブリソース管理、複雑な処理には目的と理由を日本語コメントで記す。
- すべてのC#ソースで、クラス・メソッドの役割、引数と戻り値、主要変数、処理の流れ、分岐の理由を、実装の意図が分かる日本語コメントで説明する。Windows APIの役割と制約、リソース解放・例外処理、IME取得の限界、誤表示防止条件も明記し、コードを逐語的に言い換えるだけのコメントにしない。今後追加・変更するコードにも適用する。
- 入力文字、キー入力履歴、クリップボード内容は収集・保存しない。通信・テレメトリを追加しない。
- 例外で他アプリの操作を妨げない。終了時にイベント、フック、タイマー、ネイティブ資源を解放する。

## 作業と検証
- 開始時に構成、Git状態、関連ドキュメントを確認する。
- 仕様に沿って調査、設計、実装、ビルド、自動テスト、自己レビュー、不具合修正を進める。
- 実行していない検証を成功扱いしない。変更に応じた検証結果を報告する。
- 機能仕様は `SPEC.md` に反映する。`ROADMAP.md` がローカル作業領域に存在する場合に限り、進捗・制約も反映する。このファイルは公開用コピーに含めない。
- 詳細診断ログは既定で無効とし、開発者が `-p:IMESignEnableDiagnostics=true` を明示したビルドだけで有効にする。入力内容、キー履歴、ウィンドウタイトル、プロセス名をログへ記録しない。

### 復元・ビルド・テスト手順
- まず `dotnet restore .\IMESign.slnx --configfile .\NuGet.Config` を実行する。検証用プロジェクトは `dotnet restore .\validation\ImeProbe\ImeProbe.csproj --configfile .\NuGet.Config` で個別に復元する。
- 標準画像の検証は dotnet build .\validation\AssetsGenerator\AssetsGenerator.csproj --no-restore の後、dotnet run --no-build --project .\validation\AssetsGenerator\AssetsGenerator.csproj -- .\Assets を実行する。このツールは128×128 PNGを検証するだけで、標準画像を生成・上書きしない。
- 復元成功後は `dotnet build .\IMESign.csproj --no-restore`、`dotnet build .\validation\ImeProbe\ImeProbe.csproj --no-restore` を実行する。
- アイコン生成ツールは `dotnet restore .\validation\IconGenerator\IconGenerator.csproj --configfile .\NuGet.Config` の後に `dotnet build .\validation\IconGenerator\IconGenerator.csproj --no-restore` を行い、必要な場合だけ `dotnet run --no-build --no-restore --project .\validation\IconGenerator\IconGenerator.csproj -- .\Assets\IMESign.ico .\Assets\IMESignIconPreview.png` を実行する。生成元はWPFベクター図形で、既存のImeOn/ImeOff画像には触れない。
- テストプロジェクトは `dotnet build .\tests\IMESign.UnitTests\IMESign.UnitTests.csproj --no-restore` でビルドし、独自テスト実行には `dotnet run --no-build --project .\tests\IMESign.UnitTests\IMESign.UnitTests.csproj` を使う。現状はMicrosoft.NET.Test.Sdkを使わない独自コンソールランナーのため、`dotnet test .\tests\IMESign.UnitTests\IMESign.UnitTests.csproj --no-restore` は終了コード0でもテストケースを実行しない。テスト結果は必ず `run` の出力で確認する。
- `dotnet restore` 成功後の `build` と `test` では `--no-restore` を必ず付け、ユーザー領域の共通 `NuGet.Config` を再読込させない。
- ルートの `Directory.Build.props` で有効化した .NET Analyzers（`AnalysisLevel=latest-recommended`、`EnforceCodeStyleInBuild=true`）を通常ビルドでも実行する。警告は原因を調べて修正し、警告を消すだけの目的で解析ルールを無効化したり、広い範囲で抑制したりしない。誤検知を抑制する場合は該当箇所だけに限定し、技術的理由を日本語コメントで説明する。
- 製品・テスト・検証用の全プロジェクトを `IMESign.slnx` からビルドして解析する。標準手順は `dotnet build .\IMESign.slnx --no-restore` とし、テストは既存の独自ランナーを `run --no-build --project .\tests\IMESign.UnitTests\IMESign.UnitTests.csproj` で実行して実ケース数を確認する。
