<p align="center">
  <img src="./docs/assets/readme-banner.svg" alt="PEV — A Dance of Fire and Ice를 위한 프로그래머블 이벤트" width="100%"/>
</p>

<p align="center">
  <a href="./README.md">English</a> ·
  <a href="./README.zh-CN.md">简体中文</a> ·
  <a href="./README.ja.md">日本語</a> ·
  <strong>한국어</strong>
</p>

<p align="center">
  <em>Programmable Events Core — ADOFAI 이벤트를 네이티브처럼 자연스럽고 깨끗하게, 채보와 함께.</em>
</p>

> [!IMPORTANT]
> **상태: 3.0.0 후보 버전 — 미출시, LTS 아님.** 이전 `v3.0.0` Release는 철회되었고 `3.0.0`은 [PEV Translator Contract](./docs/TRANSLATOR-CONTRACT.md)를 충족하는 다음 릴리스를 위해 예약되어 있습니다. GitHub Latest는 여전히 과거 `lts-2.1.0`이며 그 Studio는 예전 기본 활성 `simulate_script`를 포함합니다. `v3.0.0-rc.1`도 과거 프리릴리스로 **전체가 지원 대상이 아닙니다. 그 버전으로 저장한 채보는 해당 이벤트를 삭제하고 다시 추가해야 합니다**. 자세한 내용은 [Known Issues](./docs/KNOWN-ISSUES.md)와 [현재 실기 증거](./docs/evidence/2027-01-02-current/README.md)를 참고하세요.

## Agent에게 이벤트 제작 맡기기

아래 프롬프트를 유능한 Agent에게 복사하세요. 저장소의 **`pev-event-creator`** skill을 설치해 호출하는 입구일 뿐이며, grilling 인터뷰부터 제작까지의 기술적 세부 사항은 모두 skill 안에 들어 있습니다.

```text
이 저장소 `skills/pev-event-creator/` 폴더의 `pev-event-creator` skill을 당신의 스킬 디렉터리에 설치한 뒤, 그 skill의 grilling 모드로 제 요구를 인터뷰하고 PEV용 ADOFAI 커스텀 이벤트를 만들어 주세요. 한국어로 답하고, 제가 설계를 확인하기 전에는 코드를 작성하거나 빌드하지 마세요.
```

이 skill은 PEV Studio 패키지의 `PEV.Studio/skills/pev-event-creator/`에도 포함되어 있습니다 — [Skill 및 설치](./skills/README.md). 비주얼 에디터로 만들고 싶다면 [PEV Studio](./studio/README.md)를 여세요.

## 빠른 시작

**플레이어**
1. *A Dance of Fire and Ice*에 Unity Mod Manager를 설치합니다.
2. 로컬에서 빌드한 `PEV.Core-3.0.0.zip`을 UMM **Mods**에서 설치합니다. 캐시/철회된 3.0.0 아카이브나 공개된 예전 Latest/rc.1은 사용하지 마세요.
3. 채보에 필요한 `.event`를 `level.adofai`가 있는 폴더에 둡니다. 스크립트 이벤트는 즉시 실행되고, 네이티브 이벤트는 처음 한 번 SHA-256 지문 승인을 요청합니다.

**빌더** — .NET SDK(net48), Python 3.11+, Node.js 22.18+ 및 npm, ADOFAI r152 + UMM 0.33.0.0.

```powershell
python tools/restore_dependencies.py
cd studio; npm ci; cd ..
python tools/build_release.py --game-dir "<ADOFAI 설치 경로>"
python tools/test_v2_suite.py
```

릴리스 진입점은 깨끗한 트리에서 Core ZIP, Studio ZIP, 공식 `.event` 7종, `SHA256SUMS.txt`를 `dist/release-3.0.0/`에 생성합니다. 자세한 절차는 아래 [도구함과 문서](#도구함과-문서)를 보세요.

## PEV 구조

<p align="center">
  <img src="./docs/assets/readme-flow.svg" alt="PEV 아키텍처: Studio와 채보-로컬 .event가 PEV.Core로 들어가고 PEV.Host.ADOFAI가 게임에 적응" width="100%"/>
</p>

- **기능 없는 경량 코어** — 저장, UID, 로딩, 신뢰 격리, 수명주기, 최소 중재만 담당합니다. 노이즈 필드, 비디오, 컬러 그레이딩, 블랙홀 같은 구체적 효과는 모두 각자 `.event`에 있으며 `PEV.Core`에 하드코딩되지 않습니다.
- **네이티브 우선** — 액션은 네이티브 타일 이벤트에, 장식은 `AddDecoration` / `AddParticle` / `AddText` / `AddObject` 네이티브 행에 붙어 드래그, 변형, 깊이, 복제, 실행 취소/재실행, 내보내기를 게임 원래 능력으로 누립니다. (현재 실기 증거는 `AddDecoration` 행을 다루며, 나머지 세 계열은 메타데이터 주입을 별도로 테스트합니다 — KNOWN-ISSUES 참고.)
- **플레이어에게 깨끗하게** — `pev3:` 캐리어 토큰 하나만 네이티브 `tag` 끝에 두고 입력창, 목록, 오브젝트 이름, 태그에서 제거합니다. 패키지가 없으면 읽기 전용 무손실 레코드로 남습니다.
- **안정적인 개발자 언어** — [Translator Contract](./docs/TRANSLATOR-CONTRACT.md)는 추가만 허용하며, 게임 고유 적응은 `PEV.Host.ADOFAI`에 모읍니다.
- **2계층** — 대부분의 효과는 `script`(Jint JS, 신뢰 창 없음). GPU, 오디오, 에디터, 네이티브 오브젝트 능력이 꼭 필요할 때만 `native` / `hybrid` C#을 씁니다.
- **알려진 약속 충돌(솔직한 공개)** — PEV 호스트는 더 이상 `decorationImage`/`maskingTarget`을 강제로 숨기지 않지만, 일부 공식 manifest는 여전히 `hideNative`로 네이티브 항목을 숨깁니다(BlackHole: `blendMode/maskingType/maskingTarget`; Video: `maskingType/maskingTarget/syncFloorDepth`; NoiseField: `blendMode`). 구현 또는 유지보수의 명시적 예외 승인이 필요하며 [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md)에 기록되어 있습니다.

## 공식 이벤트 패키지

| 패키지 | 계층 | 보여 주는 것 |
|---|---|---|
| `CameraWarp.event` | 라이트 · JS | 네이티브 이징 카메라 이동과 플래시 |
| `ScreenShake.event` | 라이트 · JS | 대상 타일 BPM을 반영한 카메라 셰이크 |
| `Pulse.event` | 라이트 · JS | 수명주기가 제한된 부드러운 펄스 오버레이 |
| `BlackHole.event` | 네이티브 · C# | 깊이를 반영한 중력 렌즈 장식 |
| `ColorGrading.event` | 네이티브 · C# | 커브, LUT, 스코프, 에디터 위젯이 있는 전체 화면 그레이딩 |
| `Video.event` | 네이티브 · C# | 장식 기반 비디오 플레인, 내보내기, FFmpeg 캐시 |
| `NoiseField.event` | 네이티브 · C# | 다중 깊이 GPU 노이즈 필드 + 상태 액션 |

일곱 패키지는 모두 자체 완결 `.event`입니다. 업그레이드 시 기존 채보가 쓰는 패키지는 고정해 보관하세요. 하이브리드 예시는 [Studio Showcase](./studio/SHOWCASE.md)를 참고하세요.

## 도구함과 문서

| 여기서 시작 | 내용 |
|---|---|
| [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) | 이름, 의미, 추가 전용 변경을 규정하는 유일한 최상위 약속. |
| [AI & MCP 이벤트 제작 규격](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt) | manifest, `pev.*` 스크립트 API, 네이티브 `PEV.Contracts`, MCP 워크플로, Cookbook. |
| [PEV Studio & MCP](./studio/README.md) | 비주얼 이벤트 공방, 내장 템플릿, MCP 서버, 네이티브 빌드. |
| [Agent Skill: pev-event-creator](./skills/pev-event-creator/SKILL.md) | 설치 가능한 grilling 우선 워크플로. 기술 참고 문서 포함. |
| [문서 거버넌스](./docs/DOCUMENTATION-GOVERNANCE.md) | MCP/문서 4개 언어 동기화와 검토 체크리스트. |
| [Known Issues](./docs/KNOWN-ISSUES.md) | 솔직한 현황, 남은 차단 요인, 후보 게이트. |
| [현재 증거](./docs/evidence/2027-01-02-current/README.md) | 후보 해시, 실기 호환/노이즈 프로브 리포트, 증거 한계. |
| [이벤트 개발 가이드](./docs/EVENT-DEVELOPMENT-GUIDE.md) · [Studio README](./studio/README.md) | 제작과 패키징 실무. |
| [보안](./SECURITY.md) · [제3자 고지](./docs/third-party/README.md) · [라이선스](./LICENSE) | 신뢰 모델, 한계, 저작자 표시, AGPLv3 프로젝트 라이선스. |

### 빌드 및 테스트 참고

- `build_release.py`는 모든 산출물을 스테이징하고 무시된 빌드 출력을 제거하며, lockfile에서 Studio 의존성을 재설치하고 `docs/third-party` 고지 허용 목록, 내장 템플릿/AI 규격/열거 카탈로그를 검증합니다. `RELEASE DIR READY`는 깨끗한 트리에서만 출력되며 더티/`--allow-dirty` 빌드는 비릴리스 후보로 표시됩니다.
- `python tools/test_v2_suite.py`는 이벤트 runtime DLL 빌드가 먼저 필요합니다. Core 테스트는 저장소 루트에서, Studio는 `npm test`(네이티브 빌드 테스트는 `ADOFAI_GAME_DIR`)로 실행합니다.
- 이 저장소는 지속 감사 중인 후보 버전입니다. 초록 테스트를 릴리스 증거로 보기 전에 [Known Issues](./docs/KNOWN-ISSUES.md)를 읽어 주세요.

<p align="center"><sub>PEV · Programmable Events for A Dance of Fire and Ice · Contract 1 · ABI v2 · 3.0.0 후보</sub></p>
