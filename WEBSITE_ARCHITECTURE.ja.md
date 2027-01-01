# 公式サイトと公開ツールの責務

[中文](WEBSITE_ARCHITECTURE.md) · [English](WEBSITE_ARCHITECTURE.en.md)

RelaxKonOS と RelaxKonPlatform はそれぞれ独立した Git リポジトリとソリューションを持ち、同じ親ディレクトリに配置します。OS はホスト、SDK、公式アプリとモジュールを管理します。プラットフォームは OS の共有プロジェクトを参照し、パッケージ作成時はソースを読み取り専用で扱います。以下のパスはプラットフォームのルートが基準です。

| ディレクトリ | 役割 |
| --- | --- |
| [Frontend/website](Frontend/website/README.ja.md) | 公式サイトのルーティング、多言語対応、Markdown の表示 |
| [Backend/RelaxKonServer](Backend/README.ja.md) | 公式サイトとストアの API、Content 内の文書、リリースノート、ダウンロード一覧の配信 |
| [Frontend/admin](Frontend/admin/README.md) | ローカルでの投稿、審査、チャネル選択、進捗表示 |
| [Backend/RelaxKonPublisherServer](Backend/RelaxKonPublisherServer/README.md) | ループバック専用の管理 API、認可、ジョブ管理、ログ |
| [Backend/RelaxKonBuild](Backend/RelaxKonBuild/README.md) | アプリとモジュールのビルド、検証、署名、公開 |

## 公式サイト

型付きクライアントから相対パス `/api` を使います。ヘルプの更新時は `Backend/RelaxKonServer/Content/Docs` の 3 言語を揃えます。ブラウザーは API 経由で本文を取得し、ダウンロードには専用エンドポイントを使います。両バックエンドとも Angular や Razor のページを配信しません。

## ローカルでの公開作業

管理画面の出力先は `dist/admin/browser`、公式サイトは `dist/website/browser` です。管理画面と管理 API はローカル専用で、公式サイトへのデプロイ対象から除外します。ブラウザーから送信できるのは許可されたパラメーターのみです。任意のコマンドや署名鍵は送信できません。

バックエンドは独立した作業領域で成果物を準備・検証し、認可されたチャネルに公開します。公式サイトの Content を直接上書きしません。認証情報、ローカル設定、ソースのスナップショットは公開対象から除外し、認証情報と非公開設定は Git に登録しません。

[起動と検証](README.md) · 中国語、英語、日本語の各版を同時に更新してください。
