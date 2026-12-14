# Water Quality · 그림으로 보는 사용법

[English](en-us.md) · [繁體中文](zh-tw.md) · [简体中文](zh-cn.md) · [日本語](ja-jp.md) · [한국어](ko-kr.md) · [Русский](ru-ru.md) · [Deutsch](de-de.md) · [Français](fr-fr.md) · [Português](pt-br.md) · [Español](es-es.md)

**[← Water Quality · 월드 오브 워쉽 전적 조회](../README.ko.md)**　·　⬇ [water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

[게임 경로와 함선명 설정](#install) | [전투 시작과 함께 상대 실력 파악하기](#teams) | [설정 → 일반](#settings)
:--- | :--- | :---
[전투 찾기](#history) | [채팅 다시 보기](#chat) | [전투 결과 읽기](#report)
[전적 검색](#stats) | [자주 만나는 플레이어 추적](#tracker) | [기록 공유와 업데이트](#data)

> 전투 참가자 확인부터 전투 결과 분석까지 예시로 살펴봅니다. 화면에 나오는 계정과 기록은 설명을 위한 가상 데이터입니다.

<a name="install"></a>

## 01　게임 경로와 함선명 설정

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. 이 파일 하나에 .NET도 포함되어 있습니다. 마우스 오른쪽 버튼을 눌러 모두 압축 풀기를 선택하세요.
2. Windows x64 압축 파일을 모두 풀고 水質檢測器.exe를 실행하세요. 설정 → 일반에서 WorldOfWarships.exe가 있는 폴더와 서버를 선택하세요.
3. 화면 언어를 한국어로 두고 함선명 언어만 English로 설정할 수 있습니다. 약칭을 켜면 Vittorio Veneto가 V. Veneto로 표시됩니다. 미리 보기를 확인하고 ‘저장’을 누르세요.

![게임 경로와 함선명 설정](images/ko-kr-settings.png)

<a name="teams"></a>

## 02　전투 시작과 함께 상대 실력 파악하기

전투에 들어가면 ‘양 팀’을 엽니다. 왼쪽은 아군, 오른쪽은 적군입니다. 같은 함종과 단계의 상대를 찾아 행 색상으로 통산 PR을 확인한 뒤 해당 함선의 전투 수와 성적을 살펴보세요. 그림을 클릭하면 확대됩니다.

![양 팀](images/ko-kr-teams.png)

> 적군 첫 줄의 Captain_P는 통산 승률이 59.5%이지만 Yamato로 치른 207전의 승률은 52.2%입니다. 전투 수가 적으면 승률 변동이 큽니다. ‘—’는 자료가 부족하다는 뜻입니다.

![적군 · Captain_P](images/ko-kr-enemy.png)

### 양 팀 · 카르마

이름 옆 숫자는 칭찬과 신고가 반영된 카르마입니다. ‘—’는 미확인 값이며 기록의 청록색 숫자는 현재 카르마입니다.

<details>
<summary>양 팀 · 카르마</summary>

![양 팀 · 카르마](../gallery/ko-kr-karma.png)

</details>

### 팀 비교

‘양 팀’에서 계정 전체와 해당 함선의 전적을 비교하세요. 행 배경색은 통산 PR을 나타냅니다. 사이드바에서 함종별 비교와 전투 채팅도 볼 수 있습니다.

![팀 비교](../gallery/ko-kr-compare.png)

<a name="settings"></a>

## 03　설정 → 일반

**World of Warships 실행 시 Water Quality 시작**

Windows에 로그인한 후 이 창이 닫힌 경우에도 백그라운드에서 게임을 감지합니다.

![World of Warships 실행 시 Water Quality 시작](../gallery/ko-kr-start.png)

**화면 설정**　이름과 전적의 글자 크기를 따로 조절하세요.

<details>
<summary>화면 설정</summary>

![화면 설정](../gallery/ko-kr-appearance.png)

</details>

**배경**　배경 이미지와 투명도를 선택하세요.

**업데이트 및 지원**　자동으로 업데이트 다운로드 및 설치

<a name="history"></a>

## 04　전투 찾기

‘전투 기록’에서 계정을 선택하고 날짜, 지도 또는 함선명으로 검색하세요. 날짜를 펼쳐 North를 선택합니다. ‘메인 화면에 표시’로 양 팀을 보거나 ‘전투 결과’로 해당 전투를 분석하세요. 선택한 한 전투와 검색 결과 전체를 각각 CSV로 내보낼 수 있습니다.

![전투 찾기](images/ko-kr-history.png)

<details>
<summary>전투 기록 · North</summary>

![전투 기록 · North](../gallery/ko-kr-filter.png)

</details>

<a name="chat"></a>

## 05　채팅 다시 보기

‘전투 채팅’에서 리플레이를 선택하세요. 00:22에 Captain_B는 아군에게, 00:26에 Captain_A는 전대에만 메시지를 보냈습니다. 시간은 리플레이 시작 기준이며 녹화한 플레이어가 받은 메시지만 표시됩니다.

![전투 채팅](images/ko-kr-chat.png)

<a name="report"></a>

## 06　전투 결과 읽기

Captain_A는 Yamato로 피해 123,456을 기록하고 함선 2척과 항공기 4대를 격파해 기본 경험치(BXP) 1,840을 얻었습니다. 전투 PR 2,090은 같은 함선의 기준치와 비교한 점수입니다. MC는 전투 결과로 추정한 기여도입니다.

![전투 결과 읽기](images/ko-kr-report.png)

> ‘—’는 자료가 부족하다는 뜻이며 실제 0은 숫자로 표시됩니다. 리플레이 보기이 안 되면 원본 .wowsreplay 파일과 게임 버전이 호환되는지 확인하세요.

<details>
<summary>전투 결과 · 세부 열</summary>

![전투 결과 · 세부 열](../gallery/ko-kr-score.png)

</details>

<a name="stats"></a>

## 07　전적 검색

‘전적 검색’을 열면 ‘최근 전적’이 표시됩니다. 내 계정을 고르거나 다른 플레이어의 정확한 닉네임과 서버를 입력하고 ‘검색’을 누르세요. 보고서의 이름을 확인한 뒤 기간을 바꾸거나 ‘전체 전적’을 선택하세요.

![전적 검색](images/ko-kr-recent.png)

> 예시에서는 7일간 3전 2승, 평균 피해 103,456입니다. PR 옆의 35/43은 43전 중 35전으로 계산했다는 뜻입니다. 비공개 전적이거나 과거 기록과 리플레이가 부족하면 일부 수치가 표시되지 않습니다.

<a name="tracker"></a>

## 08　자주 만나는 플레이어 추적

‘플레이어 추적’은 본인을 제외한 양 팀 플레이어를 전투당 한 번씩 집계합니다. 기간을 정하고 이름을 검색한 뒤 행을 선택해 ‘추적’을 누르세요. 별표가 붙은 플레이어만 볼 수도 있습니다. 예시에서는 Captain_B를 7번 만났습니다.

![자주 만나는 플레이어 추적](images/ko-kr-tracker.png)

<a name="data"></a>

## 09　기록 공유와 업데이트

자동 기록은 기본으로 켜져 있으며 공개 전적을 매일 기록하기 위해 양 팀의 서버와 계정 ID를 전송합니다. ‘설정 → 일반’에서 꺼도 직접 검색할 수 있습니다. 전투가 보이지 않으면 필터를 초기화하고 계정, 게임 경로, 리플레이를 확인하세요.

 - 설정 → 업데이트 및 지원 → 업데이트 확인
 - 설정 → 업데이트 및 지원 → 그림으로 보는 사용법
