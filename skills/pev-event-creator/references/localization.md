# Localization Reference (`en`, `zh-CN`, `ja`, `ko`)

PEV's public docs and events target four languages: English, Simplified Chinese, Japanese, Korean. Reply in the user's language and produce localized manifest labels when requested.

## Manifest locale maps

Use locale maps for user-facing text:

```json
"name": {"en": "Beat Pulse", "zh-CN": "节拍脉冲", "ja": "ビートパルス", "ko": "비트 펄스"}
```

Normalization accepted by the runtime: `en`/`English`, `zh-CN`/`zh`/`ChineseSimplified`, `zh-TW`/`ChineseTraditional`, `ja`/`Japanese`, `ko`/`Korean`. Prefer the short keys `en`, `zh-CN`, `zh-TW`, `ja`, `ko`. For a plain string, it is used as the English/default label. Parameter labels can be strings or maps; Choice options use `{ "value": "Key", "label": {"en":"...", "zh-CN":"...", "ja":"...", "ko":"..."} }`; Note params use `"text": { ... }` or `"note"`. Group labels and decoration `listName` also accept locale maps.

## Terminology

Keep event IDs, parameter names/keys, type names, `pev.*` APIs, and technical tokens in English/ASCII. Translate only player-facing display names, labels, descriptions, and notes. Suggested consistent terms:

| Concept | zh-CN | ja | ko |
|---|---|---|---|
| Event | 事件 | イベント | 이벤트 |
| Decoration | 装饰 | デコレーション | 장식 |
| Particle | 粒子 | パーティクル | 파티클 |
| Text | 文本 | テキスト | 텍스트 |
| Object | 对象 | オブジェクト | 오브젝트 |
| Effect | 效果 | エフェクト | 효과 |
| Intensity / Strength | 强度 | 強度 | 강도 |
| Duration | 持续时间 | 継続時間 | 지속 시간 |
| Speed | 速度 | 速度 | 속도 |
| Size | 大小 | サイズ | 크기 |
| Color | 颜色 | 色 | 색상 |
| Opacity | 不透明度 | 不透明度 | 불투명도 |
| Offset | 偏移 | オフセット | 오프셋 |
| Layer / Depth | 层次/深度 | レイヤー/深度 | 레이어/깊이 |
| Ease | 缓动 | イージング | 이징 |
| Target | 目标 | 対象 | 대상 |
| Enable | 启用 | 有効 | 활성화 |
| Preview | 预览 | プレビュー | 미리보기 |
| Warning / Note | 提示 | 注意 | 참고 |

Do not translate type names (`Float`, `Choice`), enum member names, IDs, or `pev.*`. Keep labels concise so native Inspector controls do not overflow. Do not use control characters. Match punctuation style per locale; avoid adding machine-translated boilerplate.

## Documentation synchronization

Public-facing changes to the project must update all four README files (`README.md`, `README.zh-CN.md`, `README.ja.md`, `README.ko.md`) in the same change when they alter status, release assets, install steps, prompt, skill, quick start, security/resource boundaries, or claims. `docs/DOCUMENTATION-GOVERNANCE.md` is the checklist. The status block in all four is **v3.0.0 LTS, released 2027-01-02** (old Releases withdrawn, rc.1 unsupported, local-only host enum catalog, disclosed `hideNative` boundaries). Do not leave "candidate", "not released", "rc.1 supported", "simulator available" or "host-enums shipped" wording in any language, and do not claim all native fields are returned or that Studio/MCP executes scripts.

The README contains a short copy-paste prompt for installing and invoking this skill; keep that prompt equivalent across languages. Technical detail belongs in the skill references, not in the README prompt.

## Delivery

In the final answer: state the selected output path, validation result, build hashes, which locales were authored, and any unverified runtime aspects. Studio/MCP never executes package JavaScript and has no script-simulation tool, so always report runtime script behavior as unverified by Studio until an in-game playtest. Never claim Live GPU/Inspector behavior was verified from static validation alone; disclose any `hideNative` fields and trust limits.
