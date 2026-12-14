# Water Quality · 월드 오브 워쉽 전적 조회

[繁體中文](../README.md) · [English](README.en.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · **한국어** · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

양 팀의 전력을 비교하고 리플레이로 전투 결과를 확인하거나 다른 플레이어의 최근 전적을 조회할 수 있습니다. 리플레이 분석 프로그램을 따로 설치할 필요가 없습니다.

⬇　**[Windows용 다운로드](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[그림으로 보는 사용법](manual/ko-kr.md)**

![양 팀](manual/images/ko-kr-teams.png)

[게임 경로와 함선명 설정](manual/ko-kr.md#install)　 · 　[전투 시작과 함께 상대 실력 파악하기](manual/ko-kr.md#teams)　 · 　[전투 찾기](manual/ko-kr.md#history)　 · 　[전투 결과 읽기](manual/ko-kr.md#report)　 · 　[전적 검색](manual/ko-kr.md#stats)

---

## 시작하기

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> 이 파일 하나에 .NET도 포함되어 있습니다. 마우스 오른쪽 버튼을 눌러 모두 압축 풀기를 선택하세요.

1. 압축 파일을 모두 푼 뒤 `水質檢測器.exe`를 실행하세요.
2. **설정 → 일반**에서 `WorldOfWarships.exe`가 있는 게임 폴더와 서버, 화면 언어를 선택하세요. 함선명 언어는 따로 설정할 수 있습니다.
3. **전투 기록**에서 전투를 선택하면 양 팀의 전적을 보거나 CSV로 내보낼 수 있습니다. 명단만 남은 전투는 백그라운드에서 조회합니다. 진행 상황은 창 아래쪽에 표시되며 다음 실행 시 이어서 처리합니다.

**카르마**　이름 옆 숫자는 칭찬과 신고가 반영된 카르마입니다. ‘—’는 미확인 값이며 기록의 청록색 숫자는 현재 카르마입니다.

**설정 → 일반**　World of Warships 실행 시 Water Quality 시작

Windows에 로그인한 후 이 창이 닫힌 경우에도 백그라운드에서 게임을 감지합니다.

---

## 전적 읽는 법

**전적 검색**에서 최근 전적과 전체 전적을 전환할 수 있습니다. BXP는 기본 경험치입니다. PR 옆의 35/43은 43전 중 35전이 계산에 반영됐다는 뜻입니다. 확인할 수 없는 값은 —로 표시합니다. 나중에 조회한 전적은 조회 시점에 공개된 수치입니다.

## 공개 전적 기록과 로컬 데이터

자동 기록은 기본으로 켜져 있습니다. 2.4.27 이하에서 업데이트하면 이전에 꺼 두었더라도 한 번 켜집니다. **설정 → 일반**에서 끈 뒤에도 직접 검색할 수 있습니다.

Vortex에서 공개 전적을 매일 조회하기 위해 양 팀 플레이어의 서버와 계정 ID만 전송합니다. 닉네임, 소속 팀, 전투 ID, 채팅 및 리플레이 파일은 보내지 않습니다. 마지막 조회 또는 등록 후 약 31일 동안 보관하며 전적 비공개가 확인되면 삭제합니다. 첫 조회 시 이미 기록된 기간만 볼 수 있습니다. 캐시, 전투 기록 및 간략한 로그는 Windows 로컬 앱 데이터 폴더에 저장합니다. 기존 PotatoAlert 데이터베이스는 읽기 전용으로 엽니다.

## 업데이트

실행할 때와 이후 매시간 업데이트를 확인합니다. 실행 중 같은 버전은 한 번만 알립니다. **업데이트 및 지원**에서 자동 설치를 켜면 60초 후 설치하며 게임 창으로 전환하면 카운트다운이 멈춥니다. 다운로드가 중단되면 이어받고 파일 크기와 SHA-256을 확인한 뒤 설치하고 다시 시작합니다.

<details>
<summary><strong>빌드 및 검증</strong></summary>

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

Rust가 리플레이를 스트리밍 방식으로 분석합니다. C#은 점수 계산, 기록 관리, 화면 표시 및 대체 분석을 담당합니다. 배포 파일에 네이티브 라이브러리가 포함되어 있습니다. WG Public API를 사용하려면 `WATER_QUALITY_WG_APP_ID`를 설정하세요. 기본값은 Vortex입니다.

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

게임 경로와 대조할 전투 보고서 수(예시 649)를 변경하세요. 아래 명령은 예열 후 성능 측정, 캐시를 제외한 C# 및 Rust 결과 비교, 저장된 보고서 읽기 전용 검증 순으로 실행됩니다.

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```

</details>
