# ADOFAI Custom Events（`PEV.Core 3.0.0`）

> **状態（2027-01-02）：** 旧 `v3.0.0` Release は撤回済みで、`3.0.0` は [PEV Translator Contract](./docs/TRANSLATOR-CONTRACT.md) を満たす次回リリース用に留保されています。旧 `LTS-SPEC.md` / `FINAL-LTS-VERDICT.md` は歴史的スナップショットであり、現在の約束ではありません。GitHub Latest は歴史的ビルド `lts-2.1.0` のままで、その Studio は旧来の既定で有効な `simulate_script` を含み、サポート対象でも安全推奨でもありません。`v3.0.0-rc.1` は歴史的プレリリースで、**新旧を問わず譜面ではサポートされません**。影響を受けるイベントを削除して再追加してください。詳細は [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md)。


<p align="center">
  <a href="./README.md">English</a> |
  <a href="./README.zh-CN.md">简体中文</a> |
  <strong>日本語</strong> |
  <a href="./README.ko.md">한국어</a>
</p>

**Programmable Events Core（`PEV.Core`）** は、『A Dance of Fire and Ice（ADOFAI）』向けの**具体的機能を一切含まない純粋なマイクロコア MOD** です。単体完結型の `.event` パッケージを公式レベルエディタおよびプレイ実行環境へシームレスに組み込む基盤メカニズムのみを提供します。

---

## 設計思想

- **コアは完全に機能非依存**：`PEV.Core` にはノイズフィールド、動画再生、FFmpeg、カラーグレーディング、LUT、カーブ、ブラックホールといった個別機能のコードが一切ありません。すべての機能は各 `.event` パッケージ内で 100% 完結します。
- **ネイティブ優先の統合**：カスタム視覚オブジェクトは公式の `AddDecoration` 行にそのまま紐づくため、移動・拡大縮小・回転・深度・`MoveDecorations`・複数選択・一括複製・`Ctrl+Z` / `Ctrl+Y`（元に戻す／やり直し）をそのまま利用できます。制御イベントもバニラ互換の形式で保存されます。
- **クリーンなパネルとプレイヤー所有のネイティブ項目**：4 種類のオブジェクトはいずれも末尾の `pev3:<base64url>` トークンをネイティブ `tag` に保存し、PEV が入力欄・一覧・`decorationTag`・`gameObject.name`・`IParamSnapshot.Tag` から完全に取り除きます。PEV ホストは `decorationImage` / `maskingTarget` を強制非表示にしなくなりました（プローブ `shown_when_Mask=True`）が、**一部の公式マニフェストは今も `hideNative` でネイティブ項目を隠します**（BlackHole: `blendMode/maskingType/maskingTarget`、Video: `maskingType/maskingTarget/syncFloorDepth`、NoiseField: `blendMode`）。この「完全返却」との既知の矛盾は [KNOWN-ISSUES.md](./docs/KNOWN-ISSUES.md) に記載され、実装または明示的な例外承認が必要です。旧 `pev2:` は読み取り互換で、保存時に自動移行します。
- **譜面単位の読み込み**：`.event` は譜面のフォルダに置き、外部ファイルは書き出し用に明示します。
- **2 階層 `.event` アーキテクチャ**：
  - **ライト層（`JSON + JS`）**：コンパイル不要・数 KB、制限付き Jint サンドボックス内で確認ダイアログなしに即座に実行されます。
  - **ネイティブ層（C# `.dll`）**：承認したコードはゲームと同じプロセスで動作します。信頼できる配布元の指紋だけを承認してください。**現在の信頼はローカル SHA-256 指紋の TOFU 許可リストであり、発行元署名ではなく、スクリプト・素材・エントリ宣言を対象にしません**（[SECURITY.md](./SECURITY.md) 参照）。

---

## 7 つの直交インターフェース（`PEV.Contracts`）

`PEV.Contracts.dll` はイベントの 7 つのインターフェースと、別途インストールする UMM モジュール用の [オブジェクト登録 API](./src/PEV.Contracts/Objects/ObjectContracts.cs) を提供します。

1. **永続化と識別**（`PEV.Contracts.Storage`）：アクションは `EditorComment(@PEV2)`、4 種のオブジェクトは `pev3:` タグキャリア、一意 UID、旧 `pev2:` の自動移行、不変スナップショット複製。
2. **パッケージ・仮想アセット・信頼ゲート**（`PEV.Contracts.Packages`）：譜面単位の隔離ロード、ZIP 内仮想ファイルアクセス、`(packageId, sha256)` 単位の Mono アセンブリキャッシュ、SHA-256 承認と障害分離。
3. **エディタ・カスタムウィジェット・Undo/Redo トランザクション**（`PEV.Contracts.Editor`）：パネル項目の非表示／注入、`IInspectorWidget` カスタム UI スロット、`Ctrl+Z` / `Ctrl+Y` の原子的同期。
4. **タイムラインと決定的ライフサイクル**（`PEV.Contracts.Lifecycle`）：コンパイル、開始、タイルトリガー、フレーム更新、一時停止／再開、決定的リワインド、破棄。
5. **ゲーム状態ブリッジ**（`PEV.Contracts.Game`）：タイル幾何、BPM／コンダクター時計、惑星、プレイ統計、装飾、入力、リアルタイムシグナル、コンパイル時ネイティブイベント生成。
6. **視聴覚・オーバーレイ出力**（`PEV.Contracts.Output`）：装飾ビジュアルハンドル、汎用カメラポストプロセス、`scrConductor` 同期オーディオ／DSP・FFT スペクトラム、汎用オーバーレイキャンバス。
7. **実行と複数イベント調停**（`PEV.Contracts.Arbitration`）：加算合成カメラチャンネル、優先度付き障害分離ポストプロセスチェーン、楽曲ダッキング調停、優先度付き制御オーバーライドスタック、ライト層 JS サンドボックス（`pev.*`）。

---

## 公式 `.event` パッケージ

このビルドは `dist/release-3.0.0/` に Core ZIP、Studio ZIP、7 パッケージ、`SHA256SUMS.txt` を生成します。既存の譜面では元のパッケージを保持してください。

| パッケージ | 階層 | 概要 |
|---|---|---|
| `CameraWarp.event` | ライト層（JS） | イージング付き公式フラッシュ＋合成対応カメラシェイク |
| `ScreenShake.event` | ライト層（JS） | ターゲットタイル指定・BPM 連動の減衰カメラシェイク |
| `Pulse.event` | ライト層（JS） | 滑らかなフェードイン／アウト付きパルスオーバーレイ |
| `BlackHole.event` | ネイティブ層（C#） | 装飾深度連動の重力レンズ（GPU Compute＋CPU フォールバック） |
| `ColorGrading.event` | ネイティブ層（C#） | 4 ウェイカラーホイール、RGB／色相カーブ、8 バンド HSL、`.cube` LUT、リアルタイムスコープ、クロスフェード対応の本格カラーグレーディング |
| `Video.event` | ネイティブ層（C#） | 装飾上の動画再生（Fit／Fill／Stretch、トリミング、ループ、最終フレーム保持、DSP 同期、FFmpeg 自動変換キャッシュ） |
| `NoiseField.event` | ネイティブ層（C#） | 多深度 GPU ノイズフィールド（`pev.noise-field`＋状態切替 `pev.noise-field-state`）：境界波打ち、発光アウトライン、カスタム配色、惑星接触リップル |

---

## 導入と使い方

1. *A Dance of Fire and Ice* に [Unity Mod Manager（UMM）](https://www.nexusmods.com/site/mods/21) を導入します。
2. **新しくローカルビルドした** `dist/release-3.0.0/PEV.Core-3.0.0.zip` を UMM の **Mods** タブにドラッグ＆ドロップします。`v3.0.0` 正式版は未発表です。古いキャッシュや撤回済みの 3.0.0 アーカイブは使わないでください。公開済み版は [GitHub Releases](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases) を参照してください。
3. 使用したい `.event` ファイルを `level.adofai` と同じ譜面フォルダに配置し、エディタで譜面を開きます。
4. ライト層 `.event` はそのまま自動読み込みされます。ネイティブ層 `.event` を初めて読み込む際は、表示されるイベント名と SHA-256 を確認して一度承認すれば次回以降は確認なしで動作します。

---

## リポジトリ構成

```text
src/
├── PEV.Contracts/        # Event v2 + Object v1 (PEV.Contracts.dll)
├── PEV.Core/             # 具体的機能ゼロの純粋マイクロコア（PEV.Core.dll）
├── PEV.EventSDK/         # .event 開発者向け外部オープンソース補助ライブラリ
├── Events/               # 公式 7 種 .event パッケージのソースコード
└── UnityShaders/         # HLSL / Compute / Unity シェーダーソース
template-events/          # すぐ使えるパッケージ済み 2.0 .event ファイル
tools/                    # パッケージ化・リリースビルド・純粋性検査・バンドル生成ツール
docs/                     # アーキテクチャ基準・開発ガイド・サードパーティライセンス
```

---

## ビルドとテスト

必要環境：.NET SDK（`net48`）、Python 3.11 以上、Node.js 22.18 以上と npm、UMM 0.33.0.0（検証済みバージョン）導入済み ADOFAI r152。

```powershell
# 1. Jint / Acornima 依存ライブラリを復元
python tools/restore_dependencies.py

# 2. Studio のビルド/テスト依存をインストール（チェックアウトごとに 1 回）
cd studio
npm ci
cd ..

# 3. 新しいディレクトリに Core + Studio + 全 7 種 .event + SHA256SUMS.txt をビルド
python tools/build_release.py --game-dir "D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice"

# 4. コア純粋性ゲート（業務語彙 0 件）とパッケージ検証テストを実行
python tools/test_v2_suite.py
```

`build_release.py` はステージングディレクトリでビルドし、Studio ZIP に今回ビルドした 7 パッケージが埋め込まれていることを検証します。`--out` が空でない場合は古い成果物との混在を防ぐため拒否します。新しいパスを指定するか、`--replace` で全体を再構築してください。イベントパッケージを変更した後は `--sync-templates` で更新し、`template-events/` をコミットしてからクリーンチェックアウトでリリースしてください。

---

## ドキュメントとライセンス

- [2.1 期の歴史的検証記録（3.0 検証ではない・中国語）](./docs/LTS-VERIFICATION.md)
- [PEV.Core 2.0 ベースライン＆検証レポート（歴史的・中国語）](./docs/CORE-BASELINE.md)
- [PEV 2.0 `.event` 開発ガイド（中国語）](./docs/EVENT-DEVELOPMENT-GUIDE.md)
- [AI & MCP イベント作成完全仕様](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt)
- [PEV Studio · イベント工房＆MCP](./studio/README.md)
- [サードパーティライセンス](./docs/third-party/README.md)
- ライセンス：[LICENSE](./LICENSE)
