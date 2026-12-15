# Water Quality · 월드 오브 워쉽 전적 조회

[English](../README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · **한국어** · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

양 팀의 전력을 비교하고 리플레이로 전투 결과를 확인하거나 다른 플레이어의 최근 전적을 조회할 수 있습니다. 리플레이 분석 프로그램을 따로 설치할 필요가 없습니다.

⬇　**[Windows용 다운로드](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## 전투 시작부터 리플레이까지

**시작하기** | **전투와 리플레이** | **플레이어 전적**
:--- | :--- | :---
[게임 경로와 함선명 설정](#install) | [양 팀](#teams) | [카르마](#karma) · [★ 클랜 전투](#clan-battles)
[설정 → 일반](#settings) | [팀 비교](#compare) | [전적 검색](#stats)
[화면 설정](#appearance) | [전투 기록](#history) | [전체 전적](#overall)
[사이드바 숨기기](#wide) | [전투 채팅](#chat) | [플레이어 추적](#tracker)
[업데이트](#updates) | [전투 보고서](#report) | [공개 전적 기록과 로컬 데이터](#data)

> 전투 참가자 확인부터 전투 결과 분석까지 예시로 살펴봅니다. 화면에 나오는 계정과 기록은 설명을 위한 가상 데이터입니다.

<a name="teams"></a>

## 01　전투 시작과 함께 상대 실력 파악하기

전투에 들어가면 ‘양 팀’을 엽니다. 왼쪽은 아군, 오른쪽은 적군입니다. 같은 함종과 단계의 상대를 찾아 행 색상으로 통산 PR을 확인한 뒤 해당 함선의 전투 수와 성적을 살펴보세요. 그림을 클릭하면 확대됩니다.

[![양 팀](screenshots/ko-kr/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/teams.png)

> 적군의 Captain_P는 통산 승률이 59.5%이지만 Yamato로 치른 207전의 승률은 52.2%입니다. 전투 수가 적으면 승률 변동이 큽니다. ‘—’는 자료가 부족하다는 뜻입니다.

<a name="karma"></a>

### 양 팀 · 카르마

이름 옆 숫자는 칭찬과 신고가 반영된 카르마입니다. ‘—’는 미확인 값이며 기록의 청록색 숫자는 현재 카르마입니다.

<a name="clan-battles"></a>

### ★ 클랜 전투

이름 옆의 금색 ★는 서버에서 확인되는 최신 시즌 또는 그 직전 시즌에 클랜 전투에 한 번 이상 참가했다는 뜻입니다. 전적이 비공개이거나 조회할 수 없는 경우에도 별이 표시되지 않습니다.

기본값은 켜짐입니다. 표시와 조회를 중단하려면 다음 항목을 끄세요.

**설정 → 화면 설정 → 팀 테이블 → 최근 두 시즌 클랜 전투 참가자에게 ★ 표시**

금색 별은 플레이어 이름의 글자 크기에 맞춰 조절됩니다. 같은 예시 명단에서 아군 첫 줄에 있는 NorthBay 이름 왼쪽을 비교해 보세요.

**별 표시 켜기**

[![별 표시 켜기](screenshots/ko-kr/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/clan-stars-on.png)

**별 표시 끄기**

[![별 표시 끄기](screenshots/ko-kr/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/clan-stars-off.png)

[↑ 목차](#guide)

<a name="wide"></a>

### 사이드바 숨기기

사이드바를 숨기면 양 팀의 전적을 더 넓게 볼 수 있습니다. 왼쪽 위 ☰를 눌러 다시 펼치세요.

[![사이드바 숨기기](screenshots/ko-kr/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/wide.png)

<a name="compare"></a>

### 팀 비교

사이드바에서 ‘팀 비교’를 선택하세요. 위 그래프는 플레이어를 승률순으로 정렬하고 아래 그래프는 승률 분포를 보여 줍니다. 오른쪽에서 전적 공개 인원을 먼저 확인한 다음 평균과 중앙값, 함종별 차이를 비교하세요.

[![팀 비교](screenshots/ko-kr/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/compare.png)

[↑ 목차](#guide)

<a name="install"></a>

## 02　게임 경로와 함선명 설정

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. 이 파일 하나에 .NET도 포함되어 있습니다. 마우스 오른쪽 버튼을 눌러 모두 압축 풀기를 선택하세요.
2. `水質檢測器.exe`를 실행하세요. 설정 → 일반에서 `WorldOfWarships.exe`가 있는 폴더와 서버를 선택하세요.
3. 화면 언어를 한국어로 두고 함선명 언어만 English로 설정할 수 있습니다. 약칭을 켜면 Vittorio Veneto가 V. Veneto로 표시됩니다. 미리 보기를 확인하고 ‘저장’을 누르세요.

[![게임 경로와 함선명 설정](screenshots/ko-kr/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/settings.png)

[↑ 목차](#guide)

<a name="settings"></a>

## 03　설정 → 일반

**World of Warships 실행 시 Water Quality 시작**

Windows에 로그인한 후 이 창이 닫힌 경우에도 백그라운드에서 게임을 감지합니다.

[![World of Warships 실행 시 Water Quality 시작](screenshots/ko-kr/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/start.png)

<a name="appearance"></a>

**화면 설정**　이름과 전적의 글자 크기를 따로 조절하세요.

[![화면 설정](screenshots/ko-kr/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/appearance.png)

**배경**　배경 이미지와 투명도를 선택하세요.

**업데이트 및 지원**　자동으로 업데이트 다운로드 및 설치

[↑ 목차](#guide)

<a name="history"></a>

## 04　전투 찾기

‘전투 기록’에서 계정을 선택하고 날짜, 지도 또는 함선명으로 검색하세요. 날짜를 펼쳐 North를 선택합니다. ‘메인 화면에 표시’로 양 팀을 보거나 ‘전투 결과’로 해당 전투를 분석하세요. 선택한 한 전투와 검색 결과 전체를 각각 CSV로 내보낼 수 있습니다.

[![전투 찾기](screenshots/ko-kr/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/history.png)

`North`를 입력하면 12경기 중 조건에 맞는 2경기만 남습니다. 검색창 옆 ×를 누르면 전체 목록이 다시 표시됩니다.

[![전투 기록 · North](screenshots/ko-kr/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/filter.png)

명단만 남은 전투는 백그라운드에서 조회합니다. 진행 상황은 창 아래쪽에 표시되며 다음 실행 시 이어서 처리합니다.

> 전투가 보이지 않으면 필터를 초기화하고 계정, 게임 경로, 리플레이를 확인하세요.

[↑ 목차](#guide)

<a name="chat"></a>

## 05　채팅 다시 보기

‘전투 채팅’에서 리플레이를 선택하세요. 00:22에 Captain_B는 아군에게, 00:26에 Captain_A는 전대에만 메시지를 보냈습니다. 시간은 리플레이 시작 기준이며 녹화한 플레이어가 받은 메시지만 표시됩니다.

[![전투 채팅](screenshots/ko-kr/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/chat.png)

[↑ 목차](#guide)

<a name="report"></a>

## 06　전투 결과 읽기

Captain_A는 Yamato로 피해 123,456을 기록하고 함선 2척과 항공기 4대를 격파해 기본 경험치(BXP) 1,840을 얻었습니다. 전투 PR 2,090은 같은 함선의 기준치와 비교한 점수입니다. MC는 전투 결과로 추정한 기여도입니다.

[![전투 결과 · 세부 열](screenshots/ko-kr/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/score.png)

> ‘—’는 자료가 부족하다는 뜻이며 실제 0은 숫자로 표시됩니다. 리플레이 보기이 안 되면 원본 .wowsreplay 파일과 게임 버전이 호환되는지 확인하세요.

[↑ 목차](#guide)

<a name="stats"></a>

## 07　전적 검색

‘전적 검색’을 열면 ‘최근 전적’이 표시됩니다. 내 계정을 고르거나 다른 플레이어의 정확한 닉네임과 서버를 입력하고 ‘검색’을 누르세요. 보고서의 이름을 확인한 뒤 기간을 바꾸거나 ‘전체 전적’을 선택하세요.

[![전적 검색](screenshots/ko-kr/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/recent.png)

> 예시에서는 7일간 3전 2승, 평균 피해 103,456입니다. PR 옆의 35/43은 43전 중 35전으로 계산했다는 뜻입니다. 비공개 전적이거나 과거 기록과 리플레이가 부족하면 일부 수치가 표시되지 않습니다.

### 전적 읽는 법

BXP는 기본 경험치입니다. 확인할 수 없는 값은 —로 표시합니다. 나중에 조회한 전적은 조회 시점에 공개된 수치입니다.

<a name="overall"></a>

### 전체 전적

개인 전투와 전대 전투의 승률은 전투 수와 함께 비교하세요. 도넛 차트는 함종별 비중을, 막대 차트는 단계별 전투 수를 보여 줍니다.

[![전체 전적](screenshots/ko-kr/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/overall.png)

[↑ 목차](#guide)

<a name="tracker"></a>

## 08　자주 만나는 플레이어 추적

‘플레이어 추적’은 본인을 제외한 양 팀 플레이어를 전투당 한 번씩 집계합니다. 기간을 정하고 이름을 검색한 뒤 행을 선택해 ‘추적’을 누르세요. 별표가 붙은 플레이어만 볼 수도 있습니다. 예시에서는 Captain_B를 7번 만났습니다.

[![자주 만나는 플레이어 추적](screenshots/ko-kr/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/tracker.png)

[↑ 목차](#guide)

<a name="data"></a>

## 09　공개 전적 기록과 로컬 데이터

자동 기록은 기본으로 켜져 있습니다. 2.4.27 이하에서 업데이트하면 이전에 꺼 두었더라도 한 번 켜집니다. **설정 → 일반**에서 끈 뒤에도 직접 검색할 수 있습니다.

Vortex에서 공개 전적을 매일 조회하기 위해 양 팀 플레이어의 서버와 계정 ID만 전송합니다. 닉네임, 소속 팀, 전투 ID, 채팅 및 리플레이 파일은 보내지 않습니다. 마지막 조회 또는 등록 후 약 31일 동안 보관하며 전적 비공개가 확인되면 삭제합니다. 첫 조회 시 이미 기록된 기간만 볼 수 있습니다. 캐시, 전투 기록 및 간략한 로그는 Windows 로컬 앱 데이터 폴더에 저장합니다. 기존 PotatoAlert 데이터베이스는 읽기 전용으로 엽니다.

[↑ 목차](#guide)

<a name="updates"></a>

## 업데이트

**설정 → 업데이트 및 지원 → 업데이트 확인**

[![업데이트](screenshots/ko-kr/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ko-kr/updates.png)

실행할 때와 이후 매시간 업데이트를 확인합니다. 실행 중 같은 버전은 한 번만 알립니다. **업데이트 및 지원**에서 자동 설치를 켜면 60초 후 설치하며 게임 창으로 전환하면 카운트다운이 멈춥니다. 다운로드가 중단되면 이어받고 파일 크기와 SHA-256을 확인한 뒤 설치하고 다시 시작합니다.

[↑ 목차](#guide) · [빌드 및 검증](#build)

<a name="build"></a>

## 빌드 및 검증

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

[↑ 목차](#guide)
