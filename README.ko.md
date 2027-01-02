# ADOFAI Custom Events (`PEV.Core 3.0.0`)

> **상태(2027-01-02):** 이전 `v3.0.0` Release는 철회되었고, `3.0.0`은 [PEV Translator Contract](./docs/TRANSLATOR-CONTRACT.md)를 충족하는 다음 릴리스용으로 예약되어 있습니다. 오래된 `LTS-SPEC.md` / `FINAL-LTS-VERDICT.md`는 역사적 스냅샷이며 현재의 약속이 아닙니다. GitHub Latest는 여전히 역사적 빌드 `lts-2.1.0`이며 그 Studio에는 기본 활성화된 구형 `simulate_script`가 포함되어 있어 지원 또는 보안 권장 빌드가 아닙니다. `v3.0.0-rc.1`은 역사적 프리릴리스이며 **새 채보와 기존 채보 모두 지원되지 않습니다**. 영향을 받는 이벤트를 삭제하고 다시 추가하세요. 자세한 내용은 [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md).


<p align="center">
  <a href="./README.md">English</a> |
  <a href="./README.zh-CN.md">简体中文</a> |
  <a href="./README.ja.md">日本語</a> |
  <strong>한국어</strong>
</p>

**Programmable Events Core(`PEV.Core`)** 는 *얼음과 불의 춤(A Dance of Fire and Ice)* 을 위한 **구체적인 기능을 일절 포함하지 않는 순수 마이크로코어 모드**입니다. 자체 완결형 `.event` 패키지를 공식 레벨 에디터와 플레이 런타임에 자연스럽게 결합하는 순수 기반 메커니즘만 제공합니다.

---

## 핵심 설계 철학

- **코어 내 구체 기능 제로**: `PEV.Core` 는 노이즈 필드, 비디오 디코딩, FFmpeg, 컬러 그레이딩, LUT, 커브, 블랙홀 등의 개념을 전혀 알지 못합니다. 모든 개별 기능은 각 `.event` 패키지 내부에 100% 독립적으로 구현됩니다.
- **네이티브 우선 기생**: 커스텀 시각 오브젝트는 공식 `AddDecoration` 항목으로 동작하므로 드래그, 크기 조절, 회전, 깊이, `MoveDecorations`, 다중 선택, 일괄 복제, `Ctrl+Z` / `Ctrl+Y`(실행 취소/다시 실행)를 그대로 지원합니다. 제어 이벤트 역시 바닐라 호환 형식으로 안전하게 저장됩니다.
- **깔끔한 패널과 플레이어 소유 네이티브 속성**: 네 가지 오브젝트 모두 네이티브 `tag` 끝에 `pev3:<base64url>` 토큰을 저장하며, PEV 는 입력창·목록·`decorationTag`·`gameObject.name`·`IParamSnapshot.Tag` 에서 이를 완전히 제거합니다. PEV 호스트는 더 이상 `decorationImage` / `maskingTarget` 을 강제로 숨기지 않지만(프로브 `shown_when_Mask=True`), **일부 공식 매니페스트는 여전히 `hideNative` 로 네이티브 속성을 숨깁니다** (BlackHole: `blendMode/maskingType/maskingTarget`, Video: `maskingType/maskingTarget/syncFloorDepth`, NoiseField: `blendMode`). 이 “완전 반환”과의 알려진 충돌은 [KNOWN-ISSUES.md](./docs/KNOWN-ISSUES.md) 에 기록되어 있으며 구현 또는 명시적 예외 승인이 필요합니다. 이전 `pev2:` 는 읽기 호환되며 저장 시 자동 이전됩니다.
- **채보별 로드**: `.event` 파일은 채보 폴더에 두고 외부 파일은 내보내기 목록에 명시합니다.
- **이중 티어 `.event` 구조**:
  - **라이트 티어 (`JSON + JS`)**: 컴파일 불필요, 수 KB 크기이며 보안 샌드박스(Jint)에서 확인 창 없이 즉시 실행됩니다.
  - **네이티브 티어(C# `.dll`)**: 승인된 코드는 게임과 같은 프로세스에서 실행됩니다. 신뢰하는 출처의 지문만 승인하세요. **현재 신뢰는 로컬 SHA-256 지문 TOFU 허용 목록이며 발행자 서명이 아니고 스크립트·에셋·엔트리 선언을 포함하지 않습니다**([SECURITY.md](./SECURITY.md) 참조).

---

## 7대 직교 인터페이스 (`PEV.Contracts`)

`PEV.Contracts.dll` 은 7가지 이벤트 인터페이스와 별도로 설치한 UMM 모듈을 위한 [객체 등록 API](./src/PEV.Contracts/Objects/ObjectContracts.cs)를 제공합니다.

1. **영속성 및 식별** (`PEV.Contracts.Storage`): 액션은 `EditorComment(@PEV2)`, 네 가지 오브젝트는 `pev3:` 태그 캐리어, 고유 UID, 이전 `pev2:` 자동 이전, 불변 스냅샷 복제.
2. **패키지·가상 에셋·신뢰 게이트** (`PEV.Contracts.Packages`): 채보 단위 격리 로딩, ZIP 가상 파일 시스템, `(packageId, sha256)` 기반 Mono 어셈블리 캐시, SHA-256 승인 및 오류 격리.
3. **에디터·커스텀 위젯 슬롯·Undo/Redo 트랜잭션** (`PEV.Contracts.Editor`): 패널 항목 숨김/주입, `IInspectorWidget` 커스텀 UI 슬롯, 원자적 `Ctrl+Z` / `Ctrl+Y` 동기화.
4. **타임라인 및 결정론적 수명 주기** (`PEV.Contracts.Lifecycle`): 컴파일, 세션 시작, 타일 트리거, 프레임/후처리 업데이트, 일시정지/재개, 결정론적 되감기(Rewind), 해제.
5. **게임 월드 브리지** (`PEV.Contracts.Game`): 타일 지오메트리, BPM/컨덕터 시계, 행성, 플레이 통계, 장식, 입력, 실시간 시그널, 컴파일 단계 공식 이벤트 생성.
6. **시청각 및 오버레이 출력** (`PEV.Contracts.Output`): 장식 비주얼 핸들, 범용 카메라 포스트프로세싱 패스, `scrConductor` 동기화 오디오/DSP 및 FFT 스펙트럼, 오버레이 캔버스.
7. **실행 및 다중 이벤트 충돌 중재** (`PEV.Contracts.Arbitration`): 가산 합성 카메라 채널, 우선순위 기반 오류 격리 후처리 체인, 배경음악 덕킹 중재, 우선순위 제어 오버라이드 스택, 라이트 티어 JS 샌드박스(`pev.*`).

---

## 공식 `.event` 패키지

현재 빌드는 `dist/release-3.0.0/`에 Core ZIP, Studio ZIP, 일곱 패키지, `SHA256SUMS.txt`를 생성합니다. 기존 채보의 원래 패키지는 유지하세요.

| 패키지 | 티어 | 설명 |
|---|---|---|
| `CameraWarp.event` | 라이트 (JS) | 이징 지원 공식 플래시 + 합성 가능한 카메라 흔들림 |
| `ScreenShake.event` | 라이트 (JS) | 대상 타일 지정 및 변속 BPM 연동 감쇠 화면 흔들림 |
| `Pulse.event` | 라이트 (JS) | 부드러운 페이드 인/아웃 펄스 오버레이 효과 |
| `BlackHole.event` | 네이티브 (C#) | 장식 깊이 연동 중력 렌즈 (GPU Compute + CPU 폴백) |
| `ColorGrading.event` | 네이티브 (C#) | 4-Way 컬러 휠, RGB/색상 커브, 8밴드 HSL, `.cube` LUT, 실시간 스코프, 타임라인 크로스페이드 지원 풀스크린 색보정 |
| `Video.event` | 네이티브 (C#) | 장식 비디오 재생 (Fit/Fill/Stretch, 구간 트림/루프/마지막 프레임 유지, DSP 동기화, FFmpeg 자동 변환 캐시) |
| `NoiseField.event` | 네이티브 (C#) | 다중 깊이 GPU 노이즈 필드 (`pev.noise-field` + 상태 전환 `pev.noise-field-state`): 경계 파동, 외곽 발광, 커스텀 색상, 행성 접촉 파문 |

---

## 설치 및 사용 방법

1. *얼음과 불의 춤(ADOFAI)* 에 [Unity Mod Manager(UMM)](https://www.nexusmods.com/site/mods/21) 을 설치합니다.
2. **새로 로컬 빌드한** `dist/release-3.0.0/PEV.Core-3.0.0.zip`을 UMM의 **Mods** 탭에 끌어다 놓습니다. `v3.0.0` 정식 버전은 아직 발표되지 않았습니다. 오래된 캐시나 철회된 3.0.0 압축 파일은 사용하지 마세요. 공개된 버전은 [GitHub Releases](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases)를 참조하세요.
3. 채보에 사용할 `.event` 파일들을 `level.adofai` 와 같은 폴더에 넣고 에디터에서 채보를 엽니다.
4. 라이트 티어 `.event` 는 즉시 자동 로드되며, 네이티브 티어 `.event` 는 처음 로드할 때 이벤트 이름과 SHA-256 지문을 한 번 승인하면 이후부터 묻지 않고 바로 실행됩니다.

---

## 저장소 구조

```text
src/
├── PEV.Contracts/        # Event v2 + Object v1 (PEV.Contracts.dll)
├── PEV.Core/             # 구체 기능 제로 순수 마이크로코어 (PEV.Core.dll)
├── PEV.EventSDK/         # .event 제작자용 외부 오픈소스 보조 라이브러리
├── Events/               # 공식 7종 자체 완결 .event 소스 코드
└── UnityShaders/         # HLSL / Compute / Unity 셰이더 소스
template-events/          # 바로 사용 가능한 패키징 완료 2.0 .event 파일
tools/                    # 패키저, 릴리스 빌더, 순수성 검사, 셰이더 번들 도구
docs/                     # 아키텍처 베이스라인, 개발 가이드, 서드파티 라이선스
```

---

## 소스 빌드 및 테스트

요구 환경: .NET SDK (`net48`), Python 3.11+, Node.js 22.18+ 및 npm, UMM 0.33.0.0(검증된 버전)이 설치된 ADOFAI r152.

```powershell
# 1. Jint / Acornima 의존성 복원
python tools/restore_dependencies.py

# 2. Studio 빌드/테스트 의존성 설치(체크아웃당 한 번)
cd studio
npm ci
cd ..

# 3. 새 디렉터리에 Core + Studio + 공식 7종 .event + SHA256SUMS.txt 빌드
python tools/build_release.py --game-dir "D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice"

# 4. 코어 순수성 검증(코어/계약 내 기능 용어 0건) 및 패키지 유효성 테스트 실행
python tools/test_v2_suite.py
```

`build_release.py`는 스테이징 디렉터리에서 빌드하고 Studio ZIP에 방금 빌드한 7개 패키지가 포함됐는지 검증합니다. `--out`이 비어 있지 않으면 오래된 산출물과 섞이지 않도록 거부합니다. 새 경로를 지정하거나 `--replace`로 전체를 다시 빌드하세요. 이벤트 패키지를 변경한 뒤에는 `--sync-templates`로 갱신하고 `template-events/`를 커밋한 다음 깨끗한 체크아웃에서 릴리스하세요.

---

## 문서 및 라이선스

- [2.1 시기 역사 검증 기록(3.0 검증 아님, 중국어)](./docs/LTS-VERIFICATION.md)
- [PEV.Core 2.0 베이스라인 및 검증 보고서 (역사 기록, 중국어)](./docs/CORE-BASELINE.md)
- [PEV 2.0 `.event` 개발 가이드 (중국어)](./docs/EVENT-DEVELOPMENT-GUIDE.md)
- [AI & MCP 이벤트 제작 완전 명세](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt)
- [PEV Studio · 이벤트 공방 & MCP](./studio/README.md)
- [서드파티 라이선스](./docs/third-party/README.md)
- 라이선스: [LICENSE](./LICENSE)
