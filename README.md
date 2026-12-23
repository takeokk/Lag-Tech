# Lag-Tech

ゲーミングイベント用PCリアルタイムモニタリングツール

ラグや遅延の原因を随時監視し、トラブル解決を手伝う Windows 用ツールです。インストールは要りません。電源、通知、録画、Windows Update などの設定を、一括でゲーミング向けに変えて、元に戻す機能もあります。

- 紹介ページ: https://takeokk.github.io/Lag-Tech/
- ダウンロード: https://github.com/takeokk/Lag-Tech/releases
- 感想・連絡先: X [@kokkenn](https://x.com/kokkenn)

![健康診断の画面（見本）](docs/img/ok.png)

## 使う前に
- 試験版です。動作の確認は、まだ開発用の PC が中心です。
- 署名がないため、起動時に「WindowsによってPCが保護されました」と出ることがあります。
- 使い方は、zip の中の「使い方.txt」と「テスター向け.txt」をご覧ください。
- `logs` フォルダは、問題が起きたときだけ、X の DM で連絡のうえ送ってください。ふだんは不要です。PC の構成や機器の名前が入るため、Issue などの公開の場所には添付しないでください。

## 開発する方へ
C# / .NET 10 の Windows Forms アプリです。外部パッケージは使っていません。必要なのは Windows と .NET 10 SDK だけです。

```powershell
# テスト（管理者権限なしで動きます）
dotnet run --project tests/LagTech.Tests -p:NoElevate=true
# 開発版の起動（管理者権限を求めず、配布版と同時に動かせます。カクつきの計測は使えません）
dotnet run --project src/LagTech -p:NoElevate=true
# 配布物の作成（テスト → dist/<版番号>/ に EXE と zip）
powershell -ExecutionPolicy Bypass -File build.ps1
```

| 場所 | 内容 |
| :--- | :--- |
| `src/LagTech/Core` | 監視の本体、診断のルール、記録 |
| `src/LagTech/Providers` | Windows や GPU からの値の取得 |
| `src/LagTech/Actions` | 設定の適用と復元、後片付け |
| `src/LagTech/UI` | 画面 |
| `src/LagTech/Profiles` | 判定の基準と「基本ゲーミング設定」 |
| `docs` | 紹介ページ |

仕様と設計の理由は [SPEC.md](SPEC.md) にあります。特に次の3つは守ってください。
- **ゲームの邪魔をしない**: ドライバーの導入、ゲームへの割り込み、重い定期処理をしない
- **外部に送らない**: 通信は、画面右上の「ネットワーク監視」で止められる ping だけ
- **変えた設定は戻せるようにする**

不具合の報告、提案、Pull Request を歓迎します。

## ライセンス
[MIT License](LICENSE)　Copyright (c) 2026 kokken
