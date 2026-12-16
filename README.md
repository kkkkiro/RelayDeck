# RelayDeck

RelayDeck은 Windows에서 계정별 잔여 한도와 초기화권을 확인하고 원하는 계정으로 Claude Desktop 또는 Claude Code 터미널을 여는 앱입니다.

[Windows x64 실행 파일 받기](https://github.com/kkkkiro/RelayDeck/releases/latest/download/RelayDeck.exe) · [릴리스 내역](https://github.com/kkkkiro/RelayDeck/releases) · [사용 설명서](docs/guide.md)

![예시 계정 네 개를 사용한 RelayDeck 대시보드. 실행 중인 개발 팀 계정을 초록색으로 강조하고 계정별 잔여율과 초기화까지 남은 시간을 표시합니다.](docs/dashboard.png)

## 시작하기

오른쪽 위 원형 **?**를 누르면 화면 사용법이 열립니다. 기능 옆 원형 **!**에 마우스를 올리면 해당 기능을 짧게 설명합니다. [화면 사용법 보기](docs/guide-screen.png)

Windows x64에 [Claude Code](https://code.claude.com/docs/en/setup)와 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10)이 필요합니다.

1. `RelayDeck.exe`를 실행합니다. 기본 Claude Code 설정 폴더가 있으면 자동으로 연결됩니다.
2. **등록할 계정으로 [Claude 웹(claude.ai)](https://claude.ai)에 먼저 로그인하세요.** RelayDeck의 **계정 추가**에서 표시 이름을 입력하고 **추가 후 로그인**을 누릅니다. **일반 창**에서는 브라우저의 Claude 웹 계정이 연동됩니다.
3. 상단에서 **Desktop** 또는 **터미널**을 선택하세요. 모드만 바꾸면 열려 있는 창은 유지됩니다. 마지막 모드와 모드별 세션 공유 설정을 기억합니다.
4. **Desktop**에서는 **세션 공유**를 켜고 원하는 계정의 **실행** 또는 **새 창**을 누르세요. 기존 Desktop을 종료하고 Code 목록을 동기화한 뒤 선택한 계정을 엽니다. **터미널**에서는 작업 폴더를 선택하고 **실행** 또는 **이어서**를 누르세요. [터미널 화면 보기](docs/terminal.png)

Chrome에 이미 Claude가 로그인되어 있으면 계정 선택을 건너뛸 수 있습니다. 기존 로그인을 유지한 채 다른 계정을 추가하려면 **시크릿 창**을 선택하세요. 이미 등록한 행에서는 **••• → 시크릿 창에서 로그인**을 사용하세요. 시크릿 창은 이번 로그인에만 적용됩니다. [계정 추가 화면과 사용법](docs/guide.md#시작하기)

상단과 표의 **● 실행 중**은 선택한 모드에 맞춰 표시합니다. Desktop은 열린 Claude Desktop 계정을, 터미널은 실행 중인 Claude Code 터미널 계정을 보여 줍니다. [실행 중인 계정 확인](docs/guide.md#실행-중인-계정-확인)

시작할 때 새 버전을 자동 확인합니다. 하단 **새 버전 업데이트**를 누르면 변경 내용을 확인하고 설치할 수 있습니다. 비공개 저장소에 접근 가능한 GitHub CLI 로그인이 필요합니다. [업데이트 방법](docs/guide.md#relaydeck-업데이트)

기본 화면에는 `4일 3시간 남음`, `3시간 20분 남음`처럼 표시됩니다. 정확한 초기화 시각은 막대에 마우스를 올리면 볼 수 있습니다. **설정 → 한도 초기화 표시**에서 **날짜와 시각**을 선택하면 표에 직접 표시됩니다.

한도는 기본 5분 간격으로 조회합니다. **F5**로 바로 확인할 수도 있습니다. **정보 없음**은 Claude Code가 해당 항목을 제공하지 않았다는 뜻입니다.

**계정 선택 → 선택 조회**에서 등록한 개인 계정을 골라 기존 로그인으로 확인할 수 있습니다. 초기화권이 제공되지 않으면 **웹 연결**에서 별도로 인증할 수 있습니다. 이 창은 일반 Chrome의 Google 로그인 상태를 공유하지 않습니다. 연결 후 시작할 때와 정기 조회, **F5** 때 창을 띄우지 않고 확인합니다. 전체·5시간·주간·Fable 등 종류별 수량과 가장 이른 만료를 **설정 → 한도 초기화 표시**에 따라 표시합니다. [초기화권 연결과 해제](docs/guide.md#초기화권)

## 계정을 바꿔 같은 대화 이어가기

기존 창을 유지하려면 **세션 공유**를 켜고 열려는 계정에서 **••• → 기존 창 유지하고 열기**를 선택하세요. 저장된 Code 세션을 반영한 뒤 새 계정 창이 열립니다. 기존 계정에서 응답이 끝난 뒤 새 창에서 같은 대화를 선택하세요. 두 창에서 같은 대화를 동시에 진행하지 마세요.

**세션 공유**를 켜면 등록한 계정과 조직에 맞는 Desktop 프로필의 Code 탭을 15초 간격과 앱 실행 직전에 동기화합니다. 열린 프로필에 반영할 변경은 해당 앱이 완전히 종료되면 적용합니다. 일반 채팅, Cowork, 로그인과 권한은 동기화하지 않습니다. [사용법](docs/guide.md#같은-세션을-다른-계정에서-이어가기)

**자동 전환은 터미널 세션에만 적용됩니다.** 기본값은 꺼짐입니다. **터미널 → 설정 → 터미널 공유 세션**에서 참여 계정을 선택하고 새 공유 대화를 실행하거나 **기존 세션 연결 → 이어서**로 시작하세요.

**전환 우선순위**에서 **잔여율이 높은 순**(기본값) 또는 **초기화가 빠른 순**을 선택할 수 있습니다. 초기화가 빠른 순은 사용 가능한 계정 중 다음 초기화까지 남은 시간이 가장 짧은 계정을 선택합니다. [두 방식의 비교와 예시](docs/guide.md#전환-우선순위)

Claude Code에서 한도 오류가 발생하면 실제 소진 여부와 다른 계정의 잔여율을 다시 확인합니다. 전환 전 5초 동안 취소할 수 있습니다. 이전 터미널이 종료되면 다음 계정으로 같은 세션을 열고 작업 재개를 요청합니다. 자세한 조건은 [자동 전환 사용법](docs/guide.md#한도-소진-시-자동-전환)을 확인하세요.

이전 대화와 도구 실행 결과가 다음 계정의 요청에 포함될 수 있습니다. 개인용과 업무용 자료를 분리하려면 세션 공유를 끄세요. [Anthropic 이용약관](https://www.anthropic.com/legal/consumer-terms)과 소속 조직에서 자동 사용 및 대화 공유를 허용하는 계정에만 사용하세요.

## 데이터와 호환성

- RelayDeck에서 새로 여는 Desktop과 터미널에 계정별 `CLAUDE_CONFIG_DIR`를 지정합니다. 업데이트 전에 열어 둔 Desktop은 작업을 저장하고 **실행**으로 다시 열어야 적용됩니다. 별도로 시작한 작업은 해당 작업을 다시 실행해야 합니다. [계정별 실행과 세션 파일](docs/guide.md#계정별-실행과-세션-파일)
- 앱 설정은 `%LOCALAPPDATA%\RelayDeck\dashboard.json`에 저장합니다. 이전 버전의 설정이 있으면 최초 실행 시 계정 및 대화 경로를 가져오고 원본을 유지합니다.
- 사용량은 모델 프롬프트 없이 Claude Code의 실험적 `get_usage` 요청으로 가져옵니다. CLI 2.1.310에서 확인했으며, 응답 형식이 바뀌면 조회 기능에 영향을 줄 수 있습니다.
- 초기화권 웹 연결에는 Microsoft Edge WebView2 런타임이 필요합니다. 계정마다 전용 웹 프로필에 로그인이 유지됩니다. 연결하지 않으면 이 프로필을 만들거나 웹 조회를 시도하지 않습니다. 웹 페이지나 응답이 변경되면 조회되지 않을 수 있습니다.

## 소스에서 빌드하기

Windows x64와 .NET 10 SDK가 설치된 환경에서 저장소 루트의 PowerShell을 엽니다.

```powershell
.\build.ps1
```

기본 검사는 가상 계정과 테스트 대화로 실행합니다. 성공하면 `release\RelayDeck.exe`가 생성됩니다. 화면 검사용 예시 이미지는 `artifacts\render\`에 저장됩니다.

Windows 대화형 환경에서 추가로 확인하려면 빌드 후 `tests\Checks\bin\Release\net10.0-windows\win-x64\Checks.exe relay-smoke desktop-keep`을 실행합니다. 마지막 인수는 `desktop-keep`(기존 창 유지), `desktop-switch`(기존 창 종료 후 전환), `desktop`, `grants`, `help`, `independent`, `external`, `settings`, `rename`, `switch`, `reset`, `cancel`, `disabled`, `throttle`, `empty` 중 하나입니다. 테스트용 CLI와 임시 프로필을 사용하며 결과는 `artifacts\Checks` 아래의 각 `result.log`에 기록합니다.

| 경로 | 내용 |
| --- | --- |
| [src/RelayDeck](src/RelayDeck) | C# 및 WPF 앱, 계정 관리, 사용량 조회, 세션 연결 |
| [tests/Checks](tests/Checks) | 로그인 분리, 한도 계산, 세션 재개, 설정 이전, 화면 검사 |
| [docs/guide.md](docs/guide.md) | 계정 설정, 세션 공유, 문제 해결 |
| [docs/research/limit-reset-lookup.md](docs/research/limit-reset-lookup.md) | 초기화권 자동 조회 방식 조사와 실계정 검증 기록 |

이 프로젝트는 개인이 만든 비공식 도구입니다. [MIT 라이선스](LICENSE)로 배포합니다.
