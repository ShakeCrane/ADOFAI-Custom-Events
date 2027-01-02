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
> **状態：3.0.0 候補版 — 未リリース、LTS ではありません。** 旧 `v3.0.0` Release は撤回済みで、`3.0.0` は [PEV Translator Contract](./docs/TRANSLATOR-CONTRACT.md) を満たす次回リリース用に留保されています。GitHub Latest は今も歴史的 `lts-2.1.0` で、その Studio は旧来のデフォルト有効 `simulate_script` を搭載しています。`v3.0.0-rc.1` も歴史的プレリリースであり、**全体がサポート対象外です。それで保存した譜面は該当イベントを削除して再追加する必要があります**。詳しくは [Known Issues](./docs/KNOWN-ISSUES.md) と [現在の実機証跡](./docs/evidence/2027-01-02-current/README.md) を参照してください。

## Agent にイベント作成を任せる

次のプロンプトを任意の Agent にコピーしてください。リポジトリ内の **`pev-event-creator`** skill をインストールして呼び出すだけの入口です。grilling インタビューから制作までの技術的な詳細はすべて skill の中にあります。

```text
このリポジトリの `skills/pev-event-creator/` にある `pev-event-creator` skill をあなたのスキルディレクトリにインストールし、その skill の grilling モードで私の要望をヒアリングして、PEV 用の ADOFAI カスタムイベントを作ってください。日本語で応答し、私が設計を確認するまでコードを書いたりビルドしたりしないでください。
```

この skill は PEV Studio 内にも `PEV.Studio/skills/pev-event-creator/` として同梱されています — [Skill とインストール](./skills/README.md)。ビジュアルエディタで作りたい場合は [PEV Studio](./studio/README.md) を開いてください。

## クイックスタート

**プレイヤー**
1. *A Dance of Fire and Ice* に Unity Mod Manager をインストールします。
2. ローカルでビルドした `PEV.Core-3.0.0.zip` を UMM の **Mods** からインストールします。キャッシュ済み/撤回済みの 3.0.0 や、公開されている旧 Latest/rc.1 は使わないでください。
3. 譜面に必要な `.event` を `level.adofai` と同じフォルダへ置きます。スクリプトイベントは即時実行され、ネイティブイベントは初回のみ SHA-256 指紋の承認を求めます。

**ビルダー** — .NET SDK（net48）、Python 3.11+、Node.js 22.18+ と npm、ADOFAI r152 + UMM 0.33.0.0。

```powershell
python tools/restore_dependencies.py
cd studio; npm ci; cd ..
python tools/build_release.py --game-dir "<ADOFAI のインストール先>"
python tools/test_v2_suite.py
```

リリース入口はクリーンなツリーから Core ZIP、Studio ZIP、公式 `.event` 7 種、`SHA256SUMS.txt` を `dist/release-3.0.0/` に生成します。詳しい手順は下の [ツールボックスとドキュメント](#ツールボックスとドキュメント) を参照してください。

## PEV の仕組み

<p align="center">
  <img src="./docs/assets/readme-flow.svg" alt="PEV アーキテクチャ：Studio と譜面ローカルの .event が PEV.Core に入り、PEV.Host.ADOFAI がゲームへ適応" width="100%"/>
</p>

- **機能を持たない軽量コア** — 保存・UID・読み込み・信頼分離・ライフサイクル・最小限の調停だけを担当。ノイズフィールド、動画、カラーグレーディング、ブラックホールなどの具体的な効果はすべて各自の `.event` にあり、`PEV.Core` にはハードコードされません。
- **ネイティブ優先** — アクションはネイティブのタイルイベントに、装飾はネイティブの `AddDecoration` / `AddParticle` / `AddText` / `AddObject` 行に載るため、ドラッグ、変形、深度、複製、元に戻す/やり直し、書き出しはゲーム本来の能力を使えます。（現在の実機証跡は `AddDecoration` 行を対象とし、残り 3 ファミリはメタデータ注入を別途テストしています — KNOWN-ISSUES 参照。）
- **プレイヤーにとってクリーン** — `pev3:` キャリアトークン 1 個だけをネイティブ `tag` の末尾に置き、入力欄・一覧・オブジェクト名・タグから取り除きます。パッケージ不足時は読み取り専用の無損失記録として残ります。
- **安定した開発者言語** — [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) は追加のみ。ゲーム固有の適応は `PEV.Host.ADOFAI` に集約します。
- **2 階層** — ほとんどの効果は `script`（Jint JS、信頼ダイアログなし）。GPU・音声・エディタ・ネイティブオブジェクト能力が必要な場合のみ `native` / `hybrid` C# を使います。
- **既知の約束衝突（正直に開示）** — PEV ホストは `decorationImage`/`maskingTarget` を強制非表示にしなくなりましたが、一部の公式 manifest は今も `hideNative` でネイティブ項目を隠します（BlackHole：`blendMode/maskingType/maskingTarget`、Video：`maskingType/maskingTarget/syncFloorDepth`、NoiseField：`blendMode`）。実装またはメンテナによる明示的な例外承認が必要で、詳細は [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md) にあります。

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

7 パッケージはいずれも自己完結 `.event`。アップグレード時は既存譜面のパッケージを固定して保持してください。ハイブリッド例は [Studio Showcase](./studio/SHOWCASE.md) を参照。

## ツールボックスとドキュメント

| まずはここから | 内容 |
|---|---|
| [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) | 名前・意味・追加のみの変更を定める唯一の上位約束。 |
| [AI & MCP イベント作成仕様](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt) | manifest、`pev.*` スクリプト API、ネイティブ `PEV.Contracts`、MCP ワークフロー、Cookbook。 |
| [PEV Studio & MCP](./studio/README.md) | ビジュアルイベント工房、同梱テンプレート、MCP サーバー、ネイティブビルド。 |
| [Agent Skill：pev-event-creator](./skills/pev-event-creator/SKILL.md) | grilling 優先のインストール可能なワークフロー。技術リファレンス同梱。 |
| [ドキュメントガバナンス](./docs/DOCUMENTATION-GOVERNANCE.md) | MCP/文書の 4 言語同期とレビュー項目。 |
| [Known Issues](./docs/KNOWN-ISSUES.md) | 正直な現状、残る阻害要因、候補ゲート。 |
| [現在の証跡](./docs/evidence/2027-01-02-current/README.md) | 候補ハッシュ、実機互換/ノイズ探針レポート、証跡の限界。 |
| [イベント開発ガイド](./docs/EVENT-DEVELOPMENT-GUIDE.md) · [Studio README](./studio/README.md) | 制作とパッケージングの実践詳細。 |
| [セキュリティ](./SECURITY.md) · [第三者通知](./docs/third-party/README.md) · [ライセンス](./LICENSE) | 信頼モデル、制限、帰属表示、AGPLv3 プロジェクトライセンス。 |

### ビルドとテストの補足

- `build_release.py` は全成果物をステージングし、無視されたビルド出力を削除、lockfile から Studio 依存を再インストール、`docs/third-party` の通知ホワイトリスト、同梱テンプレート/AI 仕様/列挙カタログを検証します。`RELEASE DIR READY` はクリーンなツリーのみ。ダーティ/`--allow-dirty` は非リリース候補と明示されます。
- `python tools/test_v2_suite.py` は先にイベント runtime DLL のビルドが必要です。Core テストはリポジトリルートから、Studio は `npm test`（ネイティブビルド試験には `ADOFAI_GAME_DIR`）で実行します。
- 本リポジトリは継続監査中の候補版です。緑のテストをリリース証明とみなす前に [Known Issues](./docs/KNOWN-ISSUES.md) を確認してください。

<p align="center"><sub>PEV · Programmable Events for A Dance of Fire and Ice · Contract 1 · ABI v2 · 3.0.0 候補</sub></p>
