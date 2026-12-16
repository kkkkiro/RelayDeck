# RelayDeck 초기화권 자동 조회 추가 조사

2026년 12월 16일 한국 시각 기준 · Windows · 앱 버전 1.7.0-desktop.17

## 결론

Chrome에서 로그인한 Google 계정을 RelayDeck 안에서 선택하고, 확장 프로그램 설치나 외부 창, 추가 로그인, 사용량 화면 조작 없이 세 계정의 초기화권을 정기적으로 갱신하는 공식 경로는 확인하지 못했다. **현재 막힌 지점은 두 곳이다.** Google 계정 선택만으로 Claude 구독 조회 권한이 생기지 않는다. 이미 Claude에 로그인된 계정도 일반 한도 응답에서 초기화권 목록을 받지 못할 수 있다.

## 이 PC에서 확인된 범위

아래는 같은 날 앞서 수행한 실측 기록이다. 이번 추가 조사는 공개 문서와 구현을 검토했으며 계정에 다시 접속하거나 초기화권을 사용하지 않았다.

| 조회 조건 | 초기화권 확인 | 해석 |
| --- | --- | --- |
| 로그인된 Claude Desktop 세 창에서 각각 설정 → 사용량 표시 | 3/3, 두 차례 | 그 시점의 화면에서 종류와 보유 내역을 확인했다. |
| 원래 쓰던 Desktop 한 창만 남기고 사용량 화면 닫기 | 0/3 | 화면에서 읽을 자료가 없어졌다. |
| Claude Code 2.1.310 및 2.1.348의 비대화형 조회 | 0/3 | 주간 한도는 세 계정 모두 확인됐다. |
| RelayDeck으로 식별한 기존 읽기 전용 조회 | 0/3 | 세 계정 모두 HTTP 200과 함께 초기화권에 `eligible=false`, `ineligible_reason=surface`가 반환됐다. |

**0/3은 잔량이 확인된 계정 수다. 세 계정의 잔량을 0장으로 처리할 수 없다.** 응답에서 목록이 생략되거나 대상에서 제외되면 잔량은 ‘확인 불가’로 표시해야 한다.

## 추가로 확인한 경로

1. **Windows의 다중 계정 사례**. T3 Code의 12월 10일 제보에 따르면 Windows에서 Max 계정 두 개를 연결했을 때 요청하는 클라이언트와 버전에 따라 목록 누락, 버전 제한, 실제 종류별 내역 반환이 갈렸다. 다른 도구에서 성공한 사례가 있어도 RelayDeck 자체로 조회된다는 근거는 부족하다. [Windows 재현 기록](https://github.com/pingdotgg/t3code/issues/34226)
2. **CodexBar**. 사용자가 알려 준 이슈는 실제 변경으로 이어졌다. 현재 문서는 설치된 Claude Code 버전을 확인해 CLI 형식으로 요청한다고 설명한다. Anthropic은 타사 도구가 자신의 정체를 잘못 표시하는 행위를 금지한다. 이 방식을 RelayDeck의 검증된 일반 조회 경로로 채택하지 않았다. [이슈 #3895](https://github.com/steipete/CodexBar/issues/3895) · [병합된 변경](https://github.com/steipete/CodexBar/pull/4232) · [현재 동작](https://github.com/steipete/CodexBar/blob/main/docs/claude.md) · [Anthropic 로그인 지침](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)
3. **OAR의 대화형 조회**. CLI 화면을 읽어 종류별 내역을 판별하는 기능이 있다. 현재 Linux만 지원한다. 구형 지급 방식에서는 5시간 한도 도달 시 명령을 열기만 해도 한 장이 사용될 수 있어 프로젝트 문서가 주기적 조회를 명시적으로 금한다. Windows 자동 새로고침 대상으로 부적합하다. [OAR 지원 범위](https://github.com/botiverse/oar/blob/main/docs/runtimes/claude.md#limit-resets) · [조회 부작용과 제약](https://github.com/botiverse/oar/blob/main/docs/spec/account-usage.md#claude-limit-resets)
4. **Desktop의 저장된 응답**. CodeNotch의 관측에서는 일반 사용량과 초기화권 정보가 서로 다른 시각에 갱신된다. 사용량 설정을 닫은 동안 과거 값이 남을 수 있다. 이 구현의 Windows 버전에는 해당 캐시 판독기가 없다. 저장된 값을 제공한다면 마지막 확인 시각이 필요하다. [CodeNotch 구현 문서](https://github.com/vinzdg/codenotch/blob/main/docs/providers/claude-resets.md)
5. **Claude Code 상태 표시줄 및 공식 결제 연동**. 상태 표시줄에 문서화된 값에는 시간별·주간 사용률과 한도 갱신 시각 등이 있다. 종류별 초기화권 목록은 확인되지 않았다. 공식 linked billing도 Max 등 구독 플랜 연결을 지원하지 않는다. [상태 표시줄 필드](https://code.claude.com/docs/en/statusline) · [결제 연동 대상](https://support.claude.com/en/articles/18467148-use-your-claude-platform-account-in-a-third-party-app)
6. **Chrome의 Google 계정 선택**. Chrome 확장의 계정 목록 API는 개발자 채널로 제한된다. FedCM은 브라우저가 웹사이트의 로그인 과정을 중개하며, Google ID 토큰에는 수신 앱이 지정된다. RelayDeck용 Google 로그인을 추가해도 그 결과만으로 세 Claude 계정의 세션을 발급받을 수 없다. WebView2 프로필 데이터도 별도로 관리된다. [Chrome Identity](https://developer.chrome.com/docs/extensions/reference/api/identity#method-getAccounts) · [FedCM](https://developer.chrome.com/docs/identity/fedcm/overview) · [Google 토큰 검증](https://developers.google.com/identity/gsi/web/guides/verify-google-id-token) · [WebView2 프로필](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/multi-profile-support)

## 만료 시각 교차 검증

공식 Fable 5.2 출시 혜택 중 지급 대상 Max 계정의 해당 초기화권은 미국 태평양 시각 2027년 3월 8일 23시 59분에 만료된다. Windows 표준 시간대로 변환한 한국 시각은 **2027년 3월 9일 16시 59분**이며 앞서 Desktop에서 관측한 시각과 일치한다. 이 시각은 해당 혜택에 한정된다. 이미 사용한 수량이나 다른 종류의 만료일을 공지에서 추정하면 안 된다. [Fable 5.2 공식 지급 조건](https://support.claude.com/en/articles/17506494-claude-fable-5-2-launch-offers) · [초기화권 공식 안내](https://support.claude.com/en/articles/17007452-what-is-a-limit-reset)

## 다음 검증 기준

[Claude Code의 비대화형 조회 기능 요청 #108851](https://github.com/anthropics/claude-code/issues/108851)에서 조회 전용 인터페이스가 제공되면 세 계정의 기존 로그인으로 다시 대조할 수 있다. 확인 기준은 계정과 조직 일치, 사용량 화면이 닫힌 상태에서의 재조회, 종류별 남은 수량과 가장 가까운 만료 시각 일치, 조회 실패와 0장의 구분, 초기화권 미소진이다.

---

# 2차 조사와 실계정 검증 결과

2026년 12월 16일 오전(한국 시각) · 앱 버전 1.7.0-desktop.18 · 위 1차 조사의 결론을 아래 내용으로 보완한다.

## 결론

**세 계정 모두 사용량 화면을 열지 않고 초기화권을 자동 조회하는 데 성공했다.** 경로는 계정별 전용 WebView2 프로필로 공식 페이지 `claude.ai/settings/usage`를 화면에 띄우지 않고 불러오는 방식이다. 계정마다 한 번의 로그인은 여전히 필요하다. Chrome에 이미 있는 로그인을 가져다 쓰는 공식 경로는 2차 조사에서도 찾지 못했다.

## 실계정 검증 (모의 검증과 구분)

| 항목 | 결과 | 근거 |
| --- | --- | --- |
| 전용 창 로그인 후 웹 연결 | 3/3 | 사용자 화면 확인 |
| 사용량 화면을 닫은 상태의 자동 조회 | 3/3 정상 | 사용자 확인, 진단 로그에 실패 기록 없음 |
| 간헐 실패의 원인 | 주간 초기화 시각 차이 | 진단 로그 실측 −0.478초 ~ +0.388초 |
| 5시간 열 `정보 없음` | 정상 | 세 계정 모두 5시간 제한이 없는 계정 |

- 사용량 페이지는 조직 사용량 응답을 두 번 받는다. 첫 번째에는 초기화권 목록이 없고 두 번째에 있다.
- 웹과 Claude Code가 같은 주간 초기화 시각을 1초 미만 차이로 알려 준다. 초 단위 완전 일치를 요구하던 기존 대조가 값을 무작위로 버렸다. 1분 이내 차이를 같은 주기로 처리한 뒤 실패가 사라졌다.
- 마지막 확인은 로그 문구 정리와 버전 올림 직전 빌드 기준이다. 모의 검사는 210개와 WebView2 검사 5개가 통과했다.

## 2차 조사에서 확인한 공개 자료

1. **공식 안내가 가리키는 조회 위치**. Anthropic 지원 문서는 초기화권을 웹, Desktop, 모바일의 설정 → 사용량에서 확인하고 사용한다고 안내한다. 터미널과 IDE의 Claude Code에서는 사용 버튼을 제공하지 않는다고 명시한다. API, CLI 명령, 타사 도구에 대한 언급은 없다. RelayDeck의 웹 경로는 이 공식 페이지를 그대로 불러오는 방식이다. [What is a limit reset?](https://support.claude.com/en/articles/17007452-what-is-a-limit-reset)
2. **상태 표시줄**. 문서화된 `rate_limits` 필드는 5시간·7일 사용률과 초기화 시각, 지출 한도뿐이다. 초기화권 수량, 종류, 만료 필드는 없다. [상태 표시줄 문서](https://code.claude.com/docs/en/statusline)
3. **조회 전용 인터페이스 요청**. Claude Code 이슈 #108851은 12월 8일 기준 열려 있고 담당자와 Anthropic 측 답변이 없다. 댓글 다수가 읽기 전용 조회만이라도 요청한다. 보완 요청 #115587(유료 사용 전 자동 사용)도 열려 있다. [#108851](https://github.com/anthropics/claude-code/issues/108851) · [#115587](https://github.com/anthropics/claude-code/issues/115587)
4. **OAuth 경로의 조건 변화**. T3 Code 이슈의 12월 10일 Windows 재현에 따르면 같은 요청이라도 CLI로 표시한 버전이 낮으면 `ineligible_reason: "cli_version"`으로 거부되고 최신 버전 표시에서만 목록이 온다. 조건이 서버에서 바뀌고 있다. [t3code #34226](https://github.com/pingdotgg/t3code/issues/34226)
5. **다른 구현들의 방식**. CodexBar(0.71.2), Orca, jcode, OmniRoute는 모두 OAuth 사용량 요청에 초기화권 조회 매개변수를 붙이고 Claude Code CLI 형식의 User-Agent를 보낸다. CodexBar 유지관리자는 실계정 적격성은 검증하지 못했다고 적었다. Anthropic 로그인 지침은 서버에 정체를 잘못 표시하는 타사 도구를 금지한다. **RelayDeck은 이 방식을 채택하지 않는다.** [CodexBar PR #4232](https://github.com/steipete/CodexBar/pull/4232) · [Orca 구현](https://github.com/stablyai/orca/blob/main/src/main/rate-limits/providers/claude/claude-reset-grants.ts) · [jcode 문서](https://github.com/1jehuang/jcode/blob/main/docs/anthropic-fable-resets.md) · [로그인 지침](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)
6. **Desktop 캐시 방식**. CodeNotch는 Desktop이 남긴 Chromium 캐시에서 값을 읽는다. Desktop은 사용량 화면이 열려 있을 때만 초기화권을 갱신하고, Windows용 판독기는 없다고 문서에 적혀 있다. 자동 갱신 경로로 쓸 수 없다. [CodeNotch 문서](https://github.com/vinzdg/codenotch/blob/main/docs/providers/claude-resets.md)
7. **OAR 대화형 조회**. 11월 12일 병합본은 Linux만 지원하고 macOS와 Windows는 터미널을 열기 전에 거부한다. 1차 조사의 판단과 같다. [OAR PR #752](https://github.com/botiverse/oar/pull/752)
8. **Chrome 로그인 재사용**. WebView2는 앱 전용 사용자 데이터 폴더에 쿠키를 보관하고 쿠키 관리 API도 그 프로필만 다룬다. Chrome 프로필을 공유하는 공식 기능은 문서에서 찾지 못했다. Chrome 쿠키 저장소를 직접 읽는 방법은 인증정보 추출이라 제외한다. [WebView2 사용자 데이터](https://learn.microsoft.com/microsoft-edge/webview2/concepts/multi-profile-support)

## 요구사항별 최종 상태

| 요구사항 | 상태 |
| --- | --- |
| Chrome에 로그인된 Google 계정을 그대로 사용 | 불가. 공식 경로 없음. 계정당 한 번 전용 창 로그인으로 대체 |
| 확장 프로그램 없이 구현 | 충족 |
| 외부 Chrome 창 없이 조회 | 충족. 연결 때만 전용 창이 보이고 이후 조회는 화면에 띄우지 않음 |
| 재로그인·사용량 화면 없이 세 계정 자동 조회 | 충족 (실계정 3/3) |
| 종류별 구분, 합산, 가장 이른 만료 | 충족 |
| 기존 초기화 표시 방식 적용 | 충족 |
| 조회 실패·정보 없음·0장 구분 | 충족. 웹 상태 네 가지와 0장을 따로 표시 |
| 초기화권 미소비, 모델 사용량 미발생 | 설계상 충족. 페이지 읽기만 하고 사용 버튼과 요청을 만들지 않음. 수량 감소는 관측되지 않음 |

## 남은 위험

- 웹 페이지나 응답 형식이 바뀌면 조회가 멈출 수 있다. 그때는 `웹 형식 오류`나 `웹 정보 없음`으로 표시되고 진단 로그에 사유가 남는다.
- 전용 프로필의 웹 로그인이 만료되면 `웹 다시 연결`이 뜨고 그 계정만 다시 로그인해야 한다. 만료 주기는 측정하지 않았다.
- #108851의 공식 조회 인터페이스가 나오면 웹 경로를 대체할 수 있는지 다시 대조한다.
