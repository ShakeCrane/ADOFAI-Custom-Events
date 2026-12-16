# ADOFAI Custom Events (`PEV.Core 2.0`)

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
- **깔끔한 패널과 빈 기본 태그**: 내부 캐리어 속성(`decorationImage`, `maskingTarget`)은 자동으로 숨겨지며 사용자 태그나 `LevelEvent.data` 를 오염시키지 않습니다. 기본 `tag` 는 항상 비어 있습니다.
- **엄격한 단일 패키지 자급자족**: `.event` 는 현재 열린 채보 폴더에서만 불러오며 패키지 간 의존성을 금지하여, 채보를 공유할 때 파일 누락 문제를 원천 차단합니다.
- **이중 티어 `.event` 구조**:
  - **라이트 티어 (`JSON + JS`)**: 컴파일 불필요, 수 KB 크기이며 보안 샌드박스(Jint)에서 확인 창 없이 즉시 실행됩니다.
  - **네이티브 티어 (내장 C# `.dll`)**: 동결된 `PEV.Contracts` 인터페이스를 통해 엔진 한계까지 자유롭게 확장할 수 있습니다. 처음 보는 SHA-256 지문의 네이티브 `.event` 를 열 때 이벤트 이름과 SHA-256 을 한 번만 확인하며, 승인하면 영구 저장되고 거부하면 코드를 실행하지 않은 채 안전한 읽기 전용 플레이스홀더로 유지합니다.

---

## 7대 직교 인터페이스 (`PEV.Contracts`)

`PEV.Contracts.dll` 은 독립 동결 계약 어셈블리(Harmony / Jint / `Assembly-CSharp` 참조 없음)로 호스트와의 7개 직교 경계를 정의합니다:

1. **영속성 및 식별** (`PEV.Contracts.Storage`): 바닐라 호환 `EditorComment(@PEV2)` / `AddDecoration(pev2:)` 캐리어, 고유 UID, 불변 스냅샷 복제.
2. **패키지·가상 에셋·신뢰 게이트** (`PEV.Contracts.Packages`): 채보 단위 격리 로딩, ZIP 가상 파일 시스템, `(packageId, sha256)` 기반 Mono 어셈블리 캐시, SHA-256 승인 및 오류 격리.
3. **에디터·커스텀 위젯 슬롯·Undo/Redo 트랜잭션** (`PEV.Contracts.Editor`): 패널 항목 숨김/주입, `IInspectorWidget` 커스텀 UI 슬롯, 원자적 `Ctrl+Z` / `Ctrl+Y` 동기화.
4. **타임라인 및 결정론적 수명 주기** (`PEV.Contracts.Lifecycle`): 컴파일, 세션 시작, 타일 트리거, 프레임/후처리 업데이트, 일시정지/재개, 결정론적 되감기(Rewind), 해제.
5. **게임 월드 브리지** (`PEV.Contracts.Game`): 타일 지오메트리, BPM/컨덕터 시계, 행성, 플레이 통계, 장식, 입력, 실시간 시그널, 컴파일 단계 공식 이벤트 생성.
6. **시청각 및 오버레이 출력** (`PEV.Contracts.Output`): 장식 비주얼 핸들, 범용 카메라 포스트프로세싱 패스, `scrConductor` 동기화 오디오/DSP 및 FFT 스펙트럼, 오버레이 캔버스.
7. **실행 및 다중 이벤트 충돌 중재** (`PEV.Contracts.Arbitration`): 가산 합성 카메라 채널, 우선순위 기반 오류 격리 후처리 체인, 배경음악 덕킹 중재, 우선순위 제어 오버라이드 스택, 라이트 티어 JS 샌드박스(`pev.*`).

---

## 공식 `.event` 패키지

공식 2.0 패키지 7종은 [`template-events/`](./template-events) 및 [Releases 페이지](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases/latest)에서 다운로드할 수 있습니다:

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
2. [GitHub Releases](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases/latest) 에서 `PEV.Core-2.0.0.zip` 을 내려받아 UMM의 **Mods** 탭에 끌어다 놓습니다.
3. 채보에 사용할 `.event` 파일들을 `level.adofai` 와 같은 폴더에 넣고 에디터에서 채보를 엽니다.
4. 라이트 티어 `.event` 는 즉시 자동 로드되며, 네이티브 티어 `.event` 는 처음 로드할 때 이벤트 이름과 SHA-256 지문을 한 번 승인하면 이후부터 묻지 않고 바로 실행됩니다.

---

## 저장소 구조

```text
src/
├── PEV.Contracts/        # 7대 인터페이스 동결 계약 (PEV.Contracts.dll)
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

요구 환경: .NET SDK (`net48`), Python 3.10+, UMM이 설치된 ADOFAI r150.

```powershell
# 1. Jint / Acornima 의존성 복원
python tools/restore_dependencies.py

# 2. PEV.Core 2.0 릴리스 ZIP 및 공식 7종 .event 빌드
python tools/build_release.py --version 2.0.0 --game-dir "D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice"

# 3. 코어 순수성 검증(코어/계약 내 기능 용어 0건) 및 패키지 유효성 테스트 실행
python tools/test_v2_suite.py
```

---

## 문서 및 라이선스

- [PEV.Core 2.0 베이스라인 및 검증 보고서 (중국어)](./docs/CORE-BASELINE.md)
- [PEV 2.0 `.event` 개발 가이드 (중국어)](./docs/EVENT-DEVELOPMENT-GUIDE.md)
- [서드파티 라이선스](./docs/third-party/README.md)
- 라이선스: [LICENSE](./LICENSE)
