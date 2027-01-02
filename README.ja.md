<p align="center">
  <img src="./docs/assets/readme-banner.svg" alt="PEV — A Dance of Fire and Ice のためのプログラマブルイベント" width="100%"/>
</p>

<p align="center">
  <a href="./README.md">English</a> ·
  <a href="./README.zh-CN.md">简体中文</a> ·
  <strong>日本語</strong> ·
  <a href="./README.ko.md">한국어</a>
</p>

<p align="center">
  <em>Programmable Events Core — ADOFAI のイベントを、ネイティブのように自然に、クリーンに、譜面と一緒に。</em>
</p>

> [!IMPORTANT]
> **状態：v3.0.0 LTS — 2027-01-02 に正式リリース。** 正式版は `PEV.Core-3.0.0.zip`（Core + Host）、`PEV.Studio-3.0.0.zip`、公式 `.event` 7 種、`SHA256SUMS.txt` を同梱します。チェックサム・ビルドレポート・実機証跡は [v3.0.0 LTS リリース証跡](./docs/evidence/2027-01-02-v3.0.0-release/README.md) にあります。旧 GitHub Releases はすべて取り下げ済みです。`lts-2.1.0` などの旧リリースは実行可能な Release を持たない歴史的 git tag のみが残り、`v3.0.0-rc.1` の Release と tag は削除されました。`v3.0.0` が唯一の Latest です。`v3.0.0-rc.1` は歴史的プレリリースであり **全体がサポート対象外** です。それで保存し公式イベント行を含む譜面は、該当イベントを削除して再追加するか移行する必要があります。LTS が約束するのは Contract 1 内のイベントと旧 2.0/2.1 パッケージ・旧譜面の互換のみで、rc.1 は含みません。メンテナンスは凍結された仕様を中心とし、Contract/ABI、`pev.*`、manifest/storage、公式イベント公開面、MCP 公共面は追加のみ、Core/Host の内部実装は凍結されず、今後の ADOFAI/Unity 更新で必要なら Host/Core の適応を保守します。固定のカレンダー SLA/EOL は約束しません。詳細は [サポート環境](./docs/SUPPORTED.md) と [Known Issues](./docs/KNOWN-ISSUES.md) を参照してください。

## Agent にイベント作成を任せる

次のプロンプトを任意の Agent にコピーしてください。リポジトリ内の **`pev-event-creator`** skill をインストールして呼び出すだけの入口です。grilling インタビューから制作までの技術的な詳細はすべて skill の中にあります。

```text
このリポジトリの `skills/pev-event-creator/` にある `pev-event-creator` skill をあなたのスキルディレクトリにインストールし、その skill の grilling モードで私の要望をヒアリングして、PEV 用の ADOFAI カスタムイベントを作ってください。日本語で応答し、私が設計を確認するまでコードを書いたりビルドしたりしないでください。
```

この skill は PEV Studio 内にも `PEV.Studio/skills/pev-event-creator/` として同梱されています — [Skill とインストール](./skills/README.md)。ビジュアルエディタで作りたい場合は [PEV Studio](./studio/README.md) を開いてください。

## クイックスタート

**プレイヤー**
1. *A Dance of Fire and Ice* に Unity Mod Manager をインストールします。
2. v3.0.0 LTS の Release から `PEV.Core-3.0.0.zip`（工房も使う場合は `PEV.Studio-3.0.0.zip`）をダウンロードし、Release の `SHA256SUMS.txt` で全ファイルを検証します。UMM の **Mods** から `PEV.Core-3.0.0.zip` をインストールします — Core と Host の両方が含まれます。取り下げ済みの 3.0.0 ビルド、`lts-2.1.0`、`rc.1` のキャッシュ・ミラー・第三者コピーは使わないでください。
3. 正式版の `.event` を譜面の `level.adofai` と同じフォルダへ置きます（公式 7 種は Release に含まれ、チェックサム付きです）。スクリプトイベントは即時実行され、ネイティブイベントは初回のみ `runtime/**/*.dll` を対象とする SHA-256 指紋の承認を求めます。

**ビルダー** — .NET SDK（net48）、Python 3.11+、Node.js 22.18+ と npm、ADOFAI r152 + UMM 0.33.0.0。

```powershell
python tools/restore_dependencies.py
cd studio; npm ci; cd ..
python tools/build_release.py --game-dir "<ADOFAI のインストール先>"
python tools/test_v2_suite.py
```

リリース入口はクリーンなツリーから Core ZIP、Studio ZIP、公式 `.event` 7 種、`SHA256SUMS.txt` を `dist/release-3.0.0/` に生成します。`docs/host-enums.json` はコミットも同梱もされません。`build_release.py --game-dir` はローカルの正規インストールからリポジトリ外の一時ディレクトリにカタログを生成し、Studio の検証とパッキングは明示設定したローカルカタログ（`PEV_HOST_ENUMS_PATH`、`pack_event.py` と Studio ビルド自己検査は `--host-enums`）を使います。`PEV.Studio-3.0.0.zip` にはゲームデータを含まないローカル生成ツールソース（`PEV.Studio/tools/HostEnumCatalog/`）が同梱されており、リポジトリをクローンせずにカタログを生成できます。カタログがない場合、`Enum:` を含む検証は fail-closed、非 Enum の検証はそのまま動きます。詳細は [ホスト列挙カタログ](./docs/HOST-ENUM-CATALOG.md) を参照してください。

## PEV の仕組み

<p align="center">
  <img src="./docs/assets/readme-flow.svg" alt="PEV アーキテクチャ：Studio と譜面ローカルの .event が PEV.Core に入り、PEV.Host.ADOFAI がゲームへ適応" width="100%"/>
</p>

- **機能を持たない軽量コア** — 保存・UID・読み込み・信頼分離・ライフサイクル・最小限の調停だけを担当。ノイズフィールド、動画、カラーグレーディング、ブラックホールなどの具体的な効果はすべて各自の `.event` にあり、`PEV.Core` にはハードコードされません。
- **ネイティブ優先** — アクションはネイティブのタイルイベントに、装飾はネイティブの `AddDecoration` / `AddParticle` / `AddText` / `AddObject` 行に載るため、ドラッグ、変形、深度、複製、元に戻す/やり直し、書き出しはゲーム本来の能力を使えます。（v3.0.0 の実機証跡は全 4 ネイティブファミリを対象とし、AddText/AddParticle/AddObject は合成ネイティブファミリ用プローブフィクスチャで実体行・Inspector パネル・Undo/Redo・保存/再読込/書き出しを検証しています。公式 7 パッケージは引き続き `AddDecoration`/アクションキャリアを使用します。詳細は KNOWN-ISSUES 参照。）
- **プレイヤーにとってクリーン** — `pev3:` キャリアトークン 1 個だけをネイティブ `tag` の末尾に置き、入力欄・一覧・オブジェクト名・タグから取り除きます。パッケージ不足時は読み取り専用の無損失記録として残ります。
- **安定した開発者言語** — [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) は追加のみ。ゲーム固有の適応は `PEV.Host.ADOFAI` に集約し、Core/Host の内部実装は凍結しません。
- **2 階層** — ほとんどの効果は `script`（Jint JS、信頼ダイアログなし）。GPU・音声・エディタ・ネイティブオブジェクト能力が必要な場合のみ `native` / `hybrid` C# を使います。
- **既知の境界（正直に開示）** — PEV ホストは通常のキャリアで `decorationImage`/`maskingTarget` を強制非表示にしなくなりましたが、3 つの公式 manifest はカスタムレンダラーが実装していないネイティブ意味論のために意図的に `hideNative` を使います（BlackHole：`blendMode/maskingType/maskingTarget`、Video：`maskingType/maskingTarget/syncFloorDepth`、NoiseField：`blendMode`）。これは v3.0.0 LTS の明示的な仕様境界であり、すべてのネイティブ項目が返却されたと主張してはいけません。詳細は [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md) にあります。

## セキュリティと資源の境界

- **スクリプト模擬なし** — `simulate_script` は v3.0.0 LTS に含まれません。MCP サーバーはパッケージの JavaScript を決して実行せず、Studio/MCP のツール面は Node `vm` のスクリプト模擬ツールを公開せず、歴史的な `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` の逃げ道は何も有効にしません。`validate` は静的検査、`simulate_graph` はグラフノードの数値プレビューのみです。実行時のスクリプト挙動と実際の Jint フレーム時間はゲーム内試走で確認する必要があります。
- **限定的な信頼** — TrustGate は `runtime/**/*.dll` のバイト集合だけを対象にした初回 SHA-256 TOFU です。スクリプト、アセット、manifest のエントリ宣言、作者、パッケージ全体は対象外です。取り消しは次回ロード/再起動で完全に有効になり、実行中にロード済みのアセンブリはアンロードできません。ネイティブ `.event` は信頼後、プロセス内でユーザー権限のまま動作します。
- **資源上限** — スクリプト：集計メモリ 256 MiB（1 エンジン 32 MiB、同時に最大 8 エンジン）、集計 CPU は 5000 ms のローリングウィンドウあたり 2000 ms。ColorGrading：LUT 1 ファイル 16 MiB、キャッシュ 8 件/12 MiB 推定、モジュールあたりアクティブレイヤー 8。Video：FFmpeg 全体同時実行 2、キュー 16、待機 60 秒、キャッシュ 64 件/256 MiB、RT 1 面あたり 8,294,400 ピクセル以下、全体 8 RT/128 MiB 推定、セッションあたり 16 サーフェス、`ffmpeg` はシステム PATH の信頼できる絶対パスからのみ。NoiseField：全体 12 レイヤー、推定 256 MiB の RT 予算。完全な制限・仕組み・残余リスクは [SECURITY.md](./SECURITY.md) と [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md) を参照してください。

## 公式イベントパッケージ

| パッケージ | 階層 | 示すもの |
|---|---|---|
| `CameraWarp.event` | ライト · JS | ネイティブなイージング付きカメラ移動とフラッシュ |
| `ScreenShake.event` | ライト · JS | 対象タイルの BPM を考慮したカメラシェイク |
| `Pulse.event` | ライト · JS | ライフサイクルが有界な滑らかなパルスオーバーレイ |
| `BlackHole.event` | ネイティブ · C# | 深度を考慮した重力レンズ装飾 |
| `ColorGrading.event` | ネイティブ · C# | カーブ、LUT、スコープ、エディタウィジェット付き全画面グレーディング |
| `Video.event` | ネイティブ · C# | 装飾ベースの動画プレーン、書き出し、FFmpeg キャッシュ |
| `NoiseField.event` | ネイティブ · C# | マルチ深度 GPU ノイズフィールド + 状態アクション |

7 パッケージはいずれも自己完結 `.event` で、合計 8 イベントを定義します（`NoiseField.event` は装飾と状態アクションの 2 つ）。アップグレード時は既存譜面のパッケージを固定して保持してください。ハイブリッド例は [Studio Showcase](./studio/SHOWCASE.md) を参照。

## ツールボックスとドキュメント

| まずはここから | 内容 |
|---|---|
| [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) | 名前・意味・追加のみの変更を定める唯一の上位約束。 |
| [AI & MCP イベント作成仕様](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt) | manifest、`pev.*` スクリプト API、ネイティブ `PEV.Contracts`、MCP ワークフロー、Cookbook。 |
| [PEV Studio & MCP](./studio/README.md) | ビジュアルイベント工房、同梱テンプレート、MCP サーバー、ネイティブビルド。 |
| [Agent Skill：pev-event-creator](./skills/pev-event-creator/SKILL.md) | grilling 優先のインストール可能なワークフロー。技術リファレンス同梱。 |
| [ドキュメントガバナンス](./docs/DOCUMENTATION-GOVERNANCE.md) | MCP/文書の 4 言語同期とレビュー項目。 |
| [サポート環境](./docs/SUPPORTED.md) | v3.0.0 LTS のサポートマトリクス、メンテナンス約束、互換範囲。 |
| [Known Issues](./docs/KNOWN-ISSUES.md) | v3.0.0 LTS の既知制限、メンテナンス境界、残余リスク、証跡の限界。 |
| [v3.0.0 LTS リリース証跡](./docs/evidence/2027-01-02-v3.0.0-release/README.md) | リリースチェックサム、実機互換/ノイズ探針レポート、証跡の限界。 |
| [イベント開発ガイド](./docs/EVENT-DEVELOPMENT-GUIDE.md) · [Studio README](./studio/README.md) | 制作とパッケージングの実践詳細。 |
| [セキュリティ](./SECURITY.md) · [第三者通知](./docs/third-party/README.md) · [ライセンス](./LICENSE) | 信頼モデル、制限、帰属表示、AGPLv3 プロジェクトライセンス。 |

### ビルドとテストの補足

- `build_release.py` は全成果物をステージングし、無視されたビルド出力を削除、lockfile から Studio 依存を再インストール、`docs/third-party` の通知ホワイトリスト、同梱テンプレート/AI 仕様/skill を検証し、同梱・埋め込みのホスト列挙カタログを拒否します。`RELEASE DIR READY` はクリーンなツリーのみ。ダーティ/`--allow-dirty` は非リリース候補と明示されます。
- `python tools/test_v2_suite.py` は先にイベント runtime DLL のビルドが必要です。Core テストはリポジトリルートから、Studio は `npm test`（ネイティブビルド試験には `ADOFAI_GAME_DIR`）で実行します。
- v3.0.0 LTS のローカルリリースゲート：Core **131**、Python **23**、NoiseField mask **10**、Studio はゲームなし **75 pass / 2 skip**、`ADOFAI_GAME_DIR` あり **77 pass**。Contracts v2 **497** / v3 **621**、Host **683** Contract-1 項目（§2.1 に従い `[Assembly-CSharp]` エスケープハッチ 34 項目を除外）、JS **21 signatures + 9 callbacks**、MCP **15 tools / 2 prompts / 6 resources**、公式イベント **7 パッケージ / 8 イベント**、manifest **187 frozen vectors**（ローカル列挙カタログ未設定時は列挙メンバー依存の 5 例をスキップ）、storage **76 golden vectors**、legacy 指紋台帳 **37 の実資産**。
- GitHub Actions はゲーム未インストールで Studio テスト/MCP 表面チェックと静的/仕様チェック（スクリプト API、公式イベント、manifest/storage 契約とそのツールテスト）だけを実行します。Core 131、Python 23、mask 10、リリースビルド、実機テストは実行しません。CI のグリーンは実機証跡ではありません。既知の証跡限界は [Known Issues](./docs/KNOWN-ISSUES.md) を参照してください。

<p align="center"><sub>PEV · Programmable Events for A Dance of Fire and Ice · Contract 1 · ABI v2 · v3.0.0 LTS（2027-01-02）</sub></p>
