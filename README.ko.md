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
> **상태: v3.0.0 LTS — 2027-01-02 정식 출시.** 정식 릴리스는 `PEV.Core-3.0.0.zip`(Core + Host), `PEV.Studio-3.0.0.zip`, 공식 `.event` 7종, `SHA256SUMS.txt`를 포함합니다. 체크섬·빌드 보고서·실기 증거는 [v3.0.0 LTS 릴리스 증거](./docs/evidence/2027-01-02-v3.0.0-release/README.md)에 있습니다. 모든 이전 GitHub Releases는 철회되었습니다. `lts-2.1.0` 등 이전 릴리스는 실행 가능한 Release 없이 역사적 git tag로만 남아 있고, `v3.0.0-rc.1`의 Release와 tag는 삭제되었습니다. `v3.0.0`이 유일한 Latest입니다. `v3.0.0-rc.1`은 역사적 프리릴리스이며 **전체가 지원 대상이 아닙니다**: 그 버전으로 저장하고 공식 이벤트 행을 포함한 채보는 해당 이벤트를 삭제 후 다시 추가하거나 마이그레이션해야 합니다. LTS는 Contract 1 내 이벤트와 구 2.0/2.1 패키지·구 채보 호환만 약속하며 rc.1은 포함하지 않습니다. 유지보수는 동결된 명세를 중심으로 하며 Contract/ABI, `pev.*`, manifest/storage, 공식 이벤트 공개면, MCP 공개면은 추가만 허용되고 Core/Host 내부 구현은 동결되지 않으며, 향후 ADOFAI/Unity 업데이트에 적응이 필요하면 Host/Core 적응을 유지보수합니다. 고정 캘린더 SLA/EOL은 약속하지 않습니다. 자세한 내용은 [지원 환경](./docs/SUPPORTED.md)과 [Known Issues](./docs/KNOWN-ISSUES.md)를 참고하세요.

## Agent에게 이벤트 제작 맡기기

아래 프롬프트를 유능한 Agent에게 복사하세요. 저장소의 **`pev-event-creator`** skill을 설치해 호출하는 입구일 뿐이며, grilling 인터뷰부터 제작까지의 기술적 세부 사항은 모두 skill 안에 들어 있습니다.

```text
이 저장소 `skills/pev-event-creator/` 폴더의 `pev-event-creator` skill을 당신의 스킬 디렉터리에 설치한 뒤, 그 skill의 grilling 모드로 제 요구를 인터뷰하고 PEV용 ADOFAI 커스텀 이벤트를 만들어 주세요. 한국어로 답하고, 제가 설계를 확인하기 전에는 코드를 작성하거나 빌드하지 마세요.
```

이 skill은 PEV Studio 패키지의 `PEV.Studio/skills/pev-event-creator/`에도 포함되어 있습니다 — [Skill 및 설치](./skills/README.md). 비주얼 에디터로 만들고 싶다면 [PEV Studio](./studio/README.md)를 여세요.

## 빠른 시작

**플레이어**
1. *A Dance of Fire and Ice*에 Unity Mod Manager를 설치합니다.
2. v3.0.0 LTS Release에서 `PEV.Core-3.0.0.zip`(공방도 쓰려면 `PEV.Studio-3.0.0.zip`)을 내려받고 Release의 `SHA256SUMS.txt`로 모든 파일을 검증합니다. UMM **Mods**에서 `PEV.Core-3.0.0.zip`을 설치합니다 — Core와 Host가 모두 들어 있습니다. 철회된 3.0.0 빌드, `lts-2.1.0`, `rc.1`의 캐시·미러·제3자 사본은 사용하지 마세요.
3. 채보에 필요한 정식 `.event`를 `level.adofai`가 있는 폴더에 둡니다(공식 7종은 Release에 포함되고 체크섬이 제공됩니다). 스크립트 이벤트는 즉시 실행되고, 네이티브 이벤트는 처음 한 번 `runtime/**/*.dll`을 대상으로 하는 SHA-256 지문 승인을 요청합니다.

**빌더** — .NET SDK(net48), Python 3.11+, Node.js 22.18+ 및 npm, ADOFAI r152 + UMM 0.33.0.0.

```powershell
python tools/restore_dependencies.py
cd studio; npm ci; cd ..
python tools/build_release.py --game-dir "<ADOFAI 설치 경로>"
python tools/test_v2_suite.py
```

릴리스 진입점은 깨끗한 트리에서 Core ZIP, Studio ZIP, 공식 `.event` 7종, `SHA256SUMS.txt`를 `dist/release-3.0.0/`에 생성합니다. `docs/host-enums.json`은 더 이상 커밋되거나 어떤 패키지에도 포함되지 않습니다. `build_release.py --game-dir`은 사용자의 로컬 정식 설치에서 저장소 밖 임시 디렉터리로 카탈로그를 생성하고, Studio 검증과 패킹은 명시적으로 설정한 로컬 카탈로그(`PEV_HOST_ENUMS_PATH`, `pack_event.py`와 Studio 빌드 자체 검사는 `--host-enums`)를 사용합니다. `PEV.Studio-3.0.0.zip`은 게임 데이터를 전혀 포함하지 않는 로컬 생성기 소스(`PEV.Studio/tools/HostEnumCatalog/`)를 함께 제공하므로 저장소를 클론하지 않고도 카탈로그를 생성할 수 있습니다. 카탈로그가 없으면 `Enum:`이 포함된 검증은 fail-closed이고 비 Enum 검증은 그대로 동작합니다. 자세한 내용은 [호스트 열거 카탈로그](./docs/HOST-ENUM-CATALOG.md)를 참고하세요.

## PEV 구조

<p align="center">
  <img src="./docs/assets/readme-flow.svg" alt="PEV 아키텍처: Studio와 채보-로컬 .event가 PEV.Core로 들어가고 PEV.Host.ADOFAI가 게임에 적응" width="100%"/>
</p>

- **기능 없는 경량 코어** — 저장, UID, 로딩, 신뢰 격리, 수명주기, 최소 중재만 담당합니다. 노이즈 필드, 비디오, 컬러 그레이딩, 블랙홀 같은 구체적 효과는 모두 각자 `.event`에 있으며 `PEV.Core`에 하드코딩되지 않습니다.
- **네이티브 우선** — 액션은 네이티브 타일 이벤트에, 장식은 `AddDecoration` / `AddParticle` / `AddText` / `AddObject` 네이티브 행에 붙어 드래그, 변형, 깊이, 복제, 실행 취소/재실행, 내보내기를 게임 원래 능력으로 누립니다. (v3.0.0 실기 증거는 네 가지 네이티브 계열 모두를 다루며, AddText/AddParticle/AddObject는 합성 네이티브 계열 프로브 픽스처로 실제 행·Inspector 패널·Undo/Redo·저장/재열기/내보내기를 검증했습니다. 공식 7개 패키지는 계속 `AddDecoration`/액션 캐리어를 사용합니다. 정확한 범위는 KNOWN-ISSUES 참고.)
- **플레이어에게 깨끗하게** — `pev3:` 캐리어 토큰 하나만 네이티브 `tag` 끝에 두고 입력창, 목록, 오브젝트 이름, 태그에서 제거합니다. 패키지가 없으면 읽기 전용 무손실 레코드로 남습니다.
- **안정적인 개발자 언어** — [Translator Contract](./docs/TRANSLATOR-CONTRACT.md)는 추가만 허용하며, 게임 고유 적응은 `PEV.Host.ADOFAI`에 모읍니다. Core/Host 내부 구현은 동결되지 않습니다.
- **2계층** — 대부분의 효과는 `script`(Jint JS, 신뢰 창 없음). GPU, 오디오, 에디터, 네이티브 오브젝트 능력이 꼭 필요할 때만 `native` / `hybrid` C#을 씁니다.
- **알려진 경계(솔직한 공개)** — PEV 호스트는 일반 캐리어에서 더 이상 `decorationImage`/`maskingTarget`을 강제로 숨기지 않지만, 세 공식 manifest는 커스텀 렌더러가 구현하지 않은 네이티브 의미론을 위해 의도적으로 `hideNative`를 씁니다(BlackHole: `blendMode/maskingType/maskingTarget`; Video: `maskingType/maskingTarget/syncFloorDepth`; NoiseField: `blendMode`). 이는 v3.0.0 LTS의 명시적 명세 경계이며 모든 네이티브 필드가 반환되었다고 주장해서는 안 됩니다. 자세한 내용은 [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md)에 있습니다.

## 보안과 자원 경계

- **스크립트 시뮬레이션 없음** — `simulate_script`는 v3.0.0 LTS에 없습니다. MCP 서버는 패키지 JavaScript를 절대 실행하지 않으며, Studio/MCP 도구 표면은 Node `vm` 스크립트 시뮬레이션 도구를 노출하지 않고, 과거의 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` 탈출구는 아무것도 활성화하지 않습니다. `validate`는 정적 검사, `simulate_graph`는 그래프 노드 수치 미리보기만 합니다. 런타임 스크립트 동작과 실제 Jint 프레임 시간은 게임 내 재생으로 확인해야 합니다.
- **좁은 신뢰** — TrustGate는 `runtime/**/*.dll` 바이트 집합에만 적용되는 최초 사용 SHA-256 TOFU입니다. 스크립트, 에셋, manifest 엔트리 선언, 작성자, 패키지 전체는 포함하지 않습니다. 철회는 다음 로드/재시작에서 완전히 적용되며 실행 중 이미 로드된 어셈블리는 언로드할 수 없습니다. 네이티브 `.event`는 신뢰 후 프로세스 내에서 사용자 권한으로 동작합니다.
- **자원 상한** — 스크립트: 집계 메모리 256 MiB(엔진당 32 MiB, 동시 최대 8개 엔진), 집계 CPU는 5000 ms 롤링 윈도당 2000 ms. ColorGrading: LUT 파일당 16 MiB, 캐시 8개/12 MiB 추정, 모듈당 활성 레이어 8. Video: FFmpeg 전역 동시 실행 2, 대기열 16, 대기 60초, 캐시 64개/256 MiB, RT 표면당 8,294,400 픽셀 이하, 전역 8 RT/128 MiB 추정, 세션당 16개 표면, `ffmpeg`는 시스템 PATH의 신뢰할 수 있는 절대 경로만. NoiseField: 전역 12개 레이어, 256 MiB 추정 RT 예산. 전체 한도·메커니즘·잔여 위험은 [SECURITY.md](./SECURITY.md)와 [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md)를 참고하세요.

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

일곱 패키지는 모두 자체 완결 `.event`이며 합계 8개 이벤트를 정의합니다(`NoiseField.event`는 장식과 상태 액션 두 개). 업그레이드 시 기존 채보가 쓰는 패키지는 고정해 보관하세요. 하이브리드 예시는 [Studio Showcase](./studio/SHOWCASE.md)를 참고하세요.

## 도구함과 문서

| 여기서 시작 | 내용 |
|---|---|
| [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) | 이름, 의미, 추가 전용 변경을 규정하는 유일한 최상위 약속. |
| [AI & MCP 이벤트 제작 규격](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt) | manifest, `pev.*` 스크립트 API, 네이티브 `PEV.Contracts`, MCP 워크플로, Cookbook. |
| [PEV Studio & MCP](./studio/README.md) | 비주얼 이벤트 공방, 내장 템플릿, MCP 서버, 네이티브 빌드. |
| [Agent Skill: pev-event-creator](./skills/pev-event-creator/SKILL.md) | 설치 가능한 grilling 우선 워크플로. 기술 참고 문서 포함. |
| [문서 거버넌스](./docs/DOCUMENTATION-GOVERNANCE.md) | MCP/문서 4개 언어 동기화와 검토 체크리스트. |
| [지원 환경](./docs/SUPPORTED.md) | v3.0.0 LTS 지원 매트릭스, 유지보수 약속, 호환 범위. |
| [Known Issues](./docs/KNOWN-ISSUES.md) | v3.0.0 LTS의 현재 알려진 제한, 유지보수 경계, 잔여 위험, 증거 한계. |
| [v3.0.0 LTS 릴리스 증거](./docs/evidence/2027-01-02-v3.0.0-release/README.md) | 릴리스 체크섬, 실기 호환/노이즈 프로브 리포트, 증거 한계. |
| [이벤트 개발 가이드](./docs/EVENT-DEVELOPMENT-GUIDE.md) · [Studio README](./studio/README.md) | 제작과 패키징 실무. |
| [보안](./SECURITY.md) · [제3자 고지](./docs/third-party/README.md) · [라이선스](./LICENSE) | 신뢰 모델, 한계, 저작자 표시, AGPLv3 프로젝트 라이선스. |

### 빌드 및 테스트 참고

- `build_release.py`는 모든 산출물을 스테이징하고 무시된 빌드 출력을 제거하며, lockfile에서 Studio 의존성을 재설치하고 `docs/third-party` 고지 허용 목록, 내장 템플릿/AI 규격/skill을 검증하며, 동봉되거나 임베드된 호스트 열거 카탈로그를 거부합니다. `RELEASE DIR READY`는 깨끗한 트리에서만 출력되며 더티/`--allow-dirty` 빌드는 비릴리스 후보로 표시됩니다.
- `python tools/test_v2_suite.py`는 이벤트 runtime DLL 빌드가 먼저 필요합니다. Core 테스트는 저장소 루트에서, Studio는 `npm test`(네이티브 빌드 테스트는 `ADOFAI_GAME_DIR`)로 실행합니다.
- v3.0.0 LTS 로컬 릴리스 게이트: Core **131**, Python **23**, NoiseField mask **10**, Studio는 게임 없이 **75 pass / 2 skip**, `ADOFAI_GAME_DIR` 포함 **77 pass**; Contracts v2 **497** / v3 **621**, Host **683** Contract-1 항목(§2.1에 따라 `[Assembly-CSharp]` 탈출구 34개 제외), JS **21 signatures + 9 callbacks**, MCP **15 tools / 2 prompts / 6 resources**, 공식 이벤트 **7 패키지 / 8 이벤트**, manifest **187 frozen vectors**(로컬 열거 카탈로그 미설정 시 열거 멤버 의존 5개 샘플 건너뜀), storage **76 golden vectors**, legacy 지문 대장 **실제 자산 37건**.
- GitHub Actions는 게임 미설치 상태에서 Studio 테스트/MCP 표면 검사와 정적/규격 검사(스크립트 API, 공식 이벤트, manifest/storage 계약 및 도구 테스트)만 실행합니다. Core 131, Python 23, mask 10, 릴리스 빌드, 실기 테스트는 실행하지 않습니다. CI 초록불은 실기 증거가 아닙니다. 알려진 증거 한계는 [Known Issues](./docs/KNOWN-ISSUES.md)를 참고하세요.

<p align="center"><sub>PEV · Programmable Events for A Dance of Fire and Ice · Contract 1 · ABI v2 · v3.0.0 LTS (2027-01-02)</sub></p>
