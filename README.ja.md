# ADOFAI Custom Events（`PEV.Core 2.0`）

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
- **クリーンなパネルと空のデフォルトタグ**：内部キャリア項目（`decorationImage`、`maskingTarget`）は自動的に非表示となり、ユーザータグや `LevelEvent.data` を汚染しません。デフォルトの `tag` は常に空です。
- **完全単体完結パッケージ**：`.event` は現在開いている譜面フォルダ内からのみ読み込み、パッケージ間依存を禁止することで譜面共有時のファイル欠落を防ぎます。
- **2 階層 `.event` アーキテクチャ**：
  - **ライト層（`JSON + JS`）**：コンパイル不要・数 KB、制限付き Jint サンドボックス内で確認ダイアログなしに即座に実行されます。
  - **ネイティブ層（同梱 C# `.dll`）**：凍結された `PEV.Contracts` を通じてエンジン本来の性能を制限なく活用できます。未知の SHA-256 フィンガープリントを初回検出した際のみイベント名と SHA-256 を提示して承認を求め、許可すると永続記録されます。拒否した場合はコードを実行せず安全な読み取り専用プレースホルダーとして保持します。

---

## 7 つの直交インターフェース（`PEV.Contracts`）

`PEV.Contracts.dll` は独立した凍結契約アセンブリ（Harmony / Jint / `Assembly-CSharp` 依存ゼロ）であり、ホストとの全 7 境界面を定義します：

1. **永続化と識別**（`PEV.Contracts.Storage`）：バニラ互換キャリア `EditorComment(@PEV2)` / `AddDecoration(pev2:)`、一意 UID、不変スナップショット複製。
2. **パッケージ・仮想アセット・信頼ゲート**（`PEV.Contracts.Packages`）：譜面単位の隔離ロード、ZIP 内仮想ファイルアクセス、`(packageId, sha256)` 単位の Mono アセンブリキャッシュ、SHA-256 承認と障害分離。
3. **エディタ・カスタムウィジェット・Undo/Redo トランザクション**（`PEV.Contracts.Editor`）：パネル項目の非表示／注入、`IInspectorWidget` カスタム UI スロット、`Ctrl+Z` / `Ctrl+Y` の原子的同期。
4. **タイムラインと決定的ライフサイクル**（`PEV.Contracts.Lifecycle`）：コンパイル、開始、タイルトリガー、フレーム更新、一時停止／再開、決定的リワインド、破棄。
5. **ゲーム状態ブリッジ**（`PEV.Contracts.Game`）：タイル幾何、BPM／コンダクター時計、惑星、プレイ統計、装飾、入力、リアルタイムシグナル、コンパイル時ネイティブイベント生成。
6. **視聴覚・オーバーレイ出力**（`PEV.Contracts.Output`）：装飾ビジュアルハンドル、汎用カメラポストプロセス、`scrConductor` 同期オーディオ／DSP・FFT スペクトラム、汎用オーバーレイキャンバス。
7. **実行と複数イベント調停**（`PEV.Contracts.Arbitration`）：加算合成カメラチャンネル、優先度付き障害分離ポストプロセスチェーン、楽曲ダッキング調停、優先度付き制御オーバーライドスタック、ライト層 JS サンドボックス（`pev.*`）。

---

## 公式 `.event` パッケージ

7 つの公式 2.0 パッケージは [`template-events/`](./template-events) および [Releases ページ](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases/latest) から入手できます：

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
2. [GitHub Releases](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases/latest) から `PEV.Core-2.0.0.zip` をダウンロードし、UMM の **Mods** タブへドラッグ＆ドロップします。
3. 使用したい `.event` ファイルを `level.adofai` と同じ譜面フォルダに配置し、エディタで譜面を開きます。
4. ライト層 `.event` はそのまま自動読み込みされます。ネイティブ層 `.event` を初めて読み込む際は、表示されるイベント名と SHA-256 を確認して一度承認すれば次回以降は確認なしで動作します。

---

## リポジトリ構成

```text
src/
├── PEV.Contracts/        # 7 大インターフェース凍結契約（PEV.Contracts.dll）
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

必要環境：.NET SDK（`net48`）、Python 3.10 以上、UMM 導入済み ADOFAI r150。

```powershell
# 1. Jint / Acornima 依存ライブラリを復元
python tools/restore_dependencies.py

# 2. PEV.Core 2.0 リリース ZIP と全 7 種の .event をビルド
python tools/build_release.py --version 2.0.0 --game-dir "D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice"

# 3. コア純粋性ゲート（業務語彙 0 件）とパッケージ検証テストを実行
python tools/test_v2_suite.py
```

---

## ドキュメントとライセンス

- [PEV.Core 2.0 ベースライン＆検証レポート（中国語）](./docs/CORE-BASELINE.md)
- [PEV 2.0 `.event` 開発ガイド（中国語）](./docs/EVENT-DEVELOPMENT-GUIDE.md)
- [サードパーティライセンス](./docs/third-party/README.md)
- ライセンス：[LICENSE](./LICENSE)
