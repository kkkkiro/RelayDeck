# RelayDeck

여러 Claude 구독 계정의 잔여 한도와 초기화권을 한 화면에서 확인하고, 원하는 계정으로 Claude Desktop이나 Claude Code 터미널을 여는 Windows 앱입니다.

[Windows x64 실행 파일 받기](https://github.com/kkkkiro/RelayDeck/releases/latest/download/RelayDeck.exe) · [릴리스 내역](https://github.com/kkkkiro/RelayDeck/releases) · [사용 설명서](docs/guide.md)

![예시 계정 네 개를 사용한 RelayDeck 대시보드. 실행 중인 개발 팀 계정을 초록색으로 강조하고 계정별 잔여율과 초기화까지 남은 시간을 표시합니다.](docs/dashboard.png)

> 개인이 만든 비공식 도구입니다. Anthropic과 관련이 없으며 Anthropic의 지원 대상이 아닙니다.

## 주요 기능

- **계정별 잔여 한도**: 5시간, 주간 전체, 모델별 주간 한도와 초기화까지 남은 시간을 보여 줍니다.
- **초기화권**: 전체·5시간·주간·Fable 등 종류별 남은 수량과 가장 이른 만료를 보여 줍니다. RelayDeck은 초기화권을 사용하지 않고 조회만 합니다.
- **계정 선택 실행**: 고른 계정으로 Claude Desktop 또는 Claude Code 터미널을 엽니다. 지금 어느 계정이 실행 중인지 모드별로 표시합니다.
- **세션 모드**를 고르면 계정 간에 같은 대화를 이어가거나 계정별로 따로 사용할 수 있습니다.
- **세션 관리**에서 계정별 동기화 결과를 보고 필요한 항목만 다시 시도하거나 백업에서 복구할 수 있습니다.
- **사용량 추이**에서 지난 7일과 8주 동안 관측한 한도 소비량을 봅니다. 계정 행에는 추천 표시와 예상 소진 시각이 나옵니다.
- **자동 전환**: 터미널 세션에서 한도가 소진되면 여유가 있는 다른 계정으로 넘어갑니다. 기본값은 꺼짐입니다.
- **모델별 가이드**: 모델마다 둔 가이드 파일을 그 모델을 쓰는 Desktop Code 세션·터미널 세션과 서브에이전트에 자동으로 덧붙입니다. Anthropic 공식 프롬프트 가이드에서 관찰된 행동에 맞는 문구를 가져와 파일을 채울 수도 있습니다. 기본값은 꺼짐입니다.

## 요구 사항

- Windows x64
- [Claude Code](https://code.claude.com/docs/en/setup)
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10)
- 초기화권 웹 조회를 쓰려면 Microsoft Edge WebView2 런타임

## 설치

1. [최신 릴리스](https://github.com/kkkkiro/RelayDeck/releases/latest)에서 `RelayDeck.exe`를 받습니다. 설치 과정은 없고 파일 하나로 실행됩니다.
2. 실행 파일에는 코드 서명이 없어서 Windows가 처음 실행할 때 경고를 띄울 수 있습니다. 릴리스에 함께 올라온 `SHA256SUMS.txt`의 값과 아래 결과를 비교해 파일을 확인할 수 있습니다.

   ```powershell
   Get-FileHash .\RelayDeck.exe -Algorithm SHA256
   ```

## 시작하기

1. `RelayDeck.exe`를 실행합니다. 기본 Claude Code 설정 폴더가 있으면 자동으로 연결됩니다.
2. 등록할 계정으로 [Claude 웹](https://claude.ai)에 먼저 로그인한 뒤, **계정 추가**에서 표시 이름을 입력하고 **추가 후 로그인**을 누릅니다. 이미 다른 계정이 로그인되어 있으면 **시크릿 창**을 선택하세요.
3. 상단에서 **Desktop** 또는 **터미널**을 고르고 각 계정의 실행 버튼 아래에서 **합치기** 또는 **계정별**을 선택합니다. 열린 창은 그대로 유지됩니다.
4. 원하는 계정의 **실행**을 누릅니다. 터미널 모드에서는 작업 폴더를 먼저 선택합니다.

화면 오른쪽 위 **?**를 누르면 화면 사용법이 열리고, 기능 옆 **!**에 마우스를 올리면 짧은 설명이 나옵니다. 자세한 절차는 [사용 설명서](docs/guide.md#시작하기)에 있습니다. [계정 추가 화면](docs/add-account.png) · [터미널 화면](docs/terminal.png) · [화면 사용법](docs/guide-screen.png)

## 사용법

### 한도 보기

한도는 기본 5분 간격으로 조회하고 **F5**로 바로 확인할 수 있습니다. 기본 화면에는 `4일 3시간 남음`처럼 남은 시간이 표시되고, **설정 → 한도 초기화 표시**에서 **날짜와 시각**으로 바꿀 수 있습니다. 숫자는 기본적으로 **남은 비율**이며, Claude의 사용량 화면처럼 **사용한 비율**로 보려면 **설정 → 한도 숫자 표시**에서 바꿉니다. **정보 없음**은 Claude Code가 그 항목을 제공하지 않았다는 뜻입니다. 5시간 제한이 없는 계정에서는 5시간 칸이 이렇게 표시됩니다.

**설정 → Windows 알림 및 백그라운드 실행**에서 잔여량 20%·10%·5% 알림과 트레이 상주를 각각 켤 수 있습니다. 트레이에 숨긴 동안에도 설정한 간격으로 조회하고 동기화합니다. [추천 기준과 사용량 계산](docs/guide.md#계정-추천과-사용량-추이)

### 초기화권

Claude Code 응답에 초기화권이 포함되면 자동으로 표시합니다. 포함되지 않는 계정은 **계정 선택 → 웹 연결**에서 계정마다 한 번 로그인하면, 이후에는 창을 띄우지 않고 자동으로 조회합니다.

- 웹 연결은 Chrome과 분리된 전용 브라우저 프로필을 씁니다. Chrome에 이미 로그인되어 있어도 이 창에서 한 번 더 로그인해야 합니다.
- **0장**은 실제로 남은 수량이 없다는 뜻입니다. 조회하지 못한 경우는 **웹 조회 불가**, **웹 정보 없음**처럼 사유별로 따로 표시합니다.
- 조회가 일시적으로 실패하면 마지막으로 확인된 수량을 **이전 값**과 확인 시각으로 보여 줍니다.

상태별 의미와 연결 해제 방법은 [초기화권 설명](docs/guide.md#초기화권)을, 이 방식을 택한 이유는 [조사 기록](docs/research/limit-reset-lookup.md)을 참고하세요.

### 세션 모드 선택

예를 들어 A와 B에서 **합치기**, C에서 **계정별**을 선택하면 A와 B만 세션을 공유합니다. Desktop과 터미널은 계정마다 선택을 따로 기억합니다. 기존 계정은 이전 설정을 이어받고 새로 추가한 계정은 **계정별**로 시작합니다.

| 모드 | Desktop의 Code 탭 | 터미널 |
| --- | --- | --- |
| **합치기** | 참여 계정끼리 저장된 세션 목록을 동기화합니다. | 같은 작업 폴더의 대화를 다른 참여 계정으로 이어갈 수 있습니다. |
| **계정별** | 다음 실행부터 해당 계정의 대화만 표시합니다. | **실행**으로 새 대화를 시작하거나 **••• → 이 계정 세션 이어가기**로 이전 대화를 고릅니다. |

Desktop에서 Code 세션을 복사하면 원본의 **자동·수동·계획** 모드를 이어받습니다. 도구별 승인 내역, 로그인, 일반 채팅, Cowork는 동기화하지 않습니다. 이미 합친 대화의 파일과 하드 링크는 계정별로 전환해도 남습니다. [세션 모드와 저장 방식](docs/guide.md#세션-모드-선택)

같은 Desktop 세션에서 되감기 전후의 대화가 각각 이어졌다면 마지막 활동이 가장 최근인 대화로 맞춥니다. 이전 세션 목록 항목은 백업하고 두 대화 파일은 그대로 둡니다. **Desktop → 세션 관리**에서 계정별 대기·오류 원인을 확인하고 재시도하세요. **백업 복구**에서는 대상 계정과 시점을 선택해서 복구하고, 앱을 닫기 전 마지막 복구를 되돌릴 수 있습니다. [세션 복구와 백업 정리](docs/guide.md#세션-관리와-복구)

### 한도 소진 시 자동 전환

자동 전환은 터미널에서 **합치기**를 선택한 계정만 사용할 수 있고 기본값은 꺼짐입니다. **설정 → 터미널 공유 세션**에서 참여 계정을 고르면, 한도 오류가 났을 때 실제 소진 여부와 다른 계정의 잔여율을 다시 확인한 뒤 전환합니다. 전환 전 5초 동안 취소할 수 있습니다. 전환 순서는 **잔여율이 높은 순**(기본값)과 **초기화가 빠른 순** 중에서 고릅니다. [전환 조건](docs/guide.md#한도-소진-시-자동-전환) · [우선순위 비교](docs/guide.md#전환-우선순위) · [설정 화면](docs/auto-switch.png)

> 세션을 공유하면 이전 대화와 도구 실행 결과가 다음 계정의 요청에 포함될 수 있습니다. 분리할 계정은 Desktop과 터미널에서 모두 **계정별**을 선택하세요. [Anthropic 이용약관](https://www.anthropic.com/legal/consumer-terms)과 소속 조직이 자동 사용 및 대화 공유를 허용하는 계정에만 공유 기능을 사용하세요.

### 모델별 가이드 자동 적용

**설정 → 모델 가이드**에서 켜면, RelayDeck에서 여는 Claude Desktop의 Code 세션과 Claude Code 터미널 세션이 처음 도구를 쓸 때 그 세션이 쓰는 모델의 가이드 파일을 덧붙입니다. 서브에이전트에는 서브에이전트 모델의 가이드를 요청 끝에 붙입니다. 가이드는 `%LOCALAPPDATA%\RelayDeck\ModelGuides\claude-fable-5-2.md`처럼 모델 ID를 이름으로 하는 파일이고, 파일이 없는 모델에는 아무것도 넣지 않습니다. 모델을 바꾸거나 파일이 바뀌거나 대화가 압축되면 한 번 더 전달합니다.

**공식 가이드에서 가이드 파일을 자동으로 채우기**를 함께 켜면 하루에 한 번 Anthropic 문서 사이트에서 모델별 프롬프트 가이드를 가져와, 최근 7일 세션에서 실제로 관찰된 행동에 해당하는 공식 문구만 파일에 넣습니다. 직접 쓰거나 고친 파일은 바꾸지 않고, **모델 가이드 열기 → 문구 고르기**에서 넣을 문구를 직접 고를 수 있습니다. effort 같은 실행 설정은 바꾸지 않으며, 같은 창에서 공식 가이드의 시작값과 실제 사용 분포를 나란히 보여 줍니다. 두 설정 모두 기본값은 꺼짐입니다. [가이드 파일과 전달 시점](docs/guide.md#모델별-가이드-자동-적용)

## 업데이트

시작할 때 새 릴리스를 확인하고, 하단 **새 버전 업데이트**에서 변경 내용을 본 뒤 설치할 수 있습니다. GitHub 로그인이나 별도 프로그램은 필요 없습니다. 내려받은 파일은 크기와 SHA-256을 확인한 뒤에만 설치합니다. 1.7.0-desktop.18 이하에서 올라올 때는 한 번만 [릴리스 페이지](https://github.com/kkkkiro/RelayDeck/releases)에서 실행 파일을 직접 받아 교체하거나, 로그인된 GitHub CLI가 있어야 합니다. [업데이트 방법](docs/guide.md#relaydeck-업데이트)

## 데이터와 보안

- **로그인은 공식 도구가 처리합니다.** 계정별로 `CLAUDE_CONFIG_DIR`를 지정해 Claude Code를 실행하고, 로그인과 사용량 조회는 Claude Code가 수행합니다. RelayDeck은 비밀번호, OAuth 토큰, 브라우저 쿠키를 읽거나 복사하지 않습니다.
- **계정 정보를 외부로 보내지 않습니다.** 통신 대상은 Claude Code와 Claude 웹, 그리고 업데이트 확인용 GitHub입니다. GitHub에는 로그인 정보 없이 요청합니다.
- **사용량 조회는 모델을 호출하지 않습니다.** Claude Code의 실험적 `get_usage` 요청을 쓰며 프롬프트를 보내지 않습니다.
- **초기화권 웹 조회는 공식 사용량 페이지를 불러옵니다.** 다른 앱인 것처럼 표시해서 요청하지 않습니다.
- **모델 가이드는 이 PC 안에서 처리합니다.** 기능을 켠 동안 여는 터미널에는 실행 시점의 훅 설정을 추가하고, Desktop에는 RelayDeck 폴더에 만든 훅 플러그인의 위치를 환경 변수로 넘깁니다. 훅은 `127.0.0.1`의 RelayDeck으로만 요청합니다. Claude Code가 보내는 요청에는 도구 입력이 들어 있지만 RelayDeck은 모델·세션 ID·도구 이름·에이전트 항목만 읽고 아무것도 저장하지 않습니다. 서브에이전트를 시작하는 요청에만 가이드를 붙여 돌려줍니다. 최근 7일 분석도 세션 기록을 이 PC에서 읽어 숫자만 계산합니다. `~/.claude/settings.json`을 비롯한 Claude 설정 파일은 고치지 않습니다.
- **공식 가이드를 가져올 때만 외부로 요청합니다.** 자동 채우기를 켰거나 **공식 가이드에서 지금 채우기**·**문구 고르기**를 눌렀을 때 `platform.claude.com`의 공개 문서 페이지를 로그인 없이 읽습니다. 요청에는 모델 ID와 RelayDeck 버전만 들어가고 계정 정보나 세션 내용은 보내지 않습니다.
- **저장 위치**는 `%LOCALAPPDATA%\RelayDeck`입니다. 앱 설정은 `dashboard.json`, 계정별 Claude 설정은 `Profiles`, 웹 연결 로그인은 `ResetBrowser`, 모델 가이드 파일과 채우기 기록은 `ModelGuides`, Desktop에 넘기는 훅 플러그인은 `GuidePlugin`에 있습니다. `Profiles`와 `ResetBrowser`에는 로그인 상태가 들어 있으니 다른 사람과 공유하지 마세요.

항목별 설명은 [저장과 로그인](docs/guide.md#저장과-로그인)에 있습니다.

## 알려진 제한

- Windows x64 전용입니다.
- 사용량 조회는 Claude Code CLI 2.1.310에서 확인했습니다. 실험적 요청이라 CLI 응답 형식이 바뀌면 조회되지 않을 수 있습니다.
- 초기화권 웹 조회는 Claude 웹 페이지나 응답이 바뀌면 멈출 수 있습니다. 조직을 공유하는 팀 계정에는 웹 연결을 제공하지 않습니다.
- Desktop 화면에서 초기화권을 읽는 보조 기능은 한국어 화면에서만 동작합니다.
- RelayDeck에서 연 Desktop과 터미널에만 계정이 지정됩니다. 다른 방법으로 이미 열어 둔 창은 **실행**으로 다시 열어야 적용됩니다. [계정별 실행과 세션 파일](docs/guide.md#계정별-실행과-세션-파일)
- 모델별 가이드는 RelayDeck의 **실행**으로 연 Desktop의 Code 세션과 Claude Code 2.1.345 이상의 터미널 세션에 적용됩니다. 이미 열려 있던 Desktop과 터미널, Desktop의 일반 채팅에는 적용되지 않고, RelayDeck을 종료한 동안에는 세션이 가이드 없이 동작합니다. effort 같은 실행 설정은 RelayDeck이 바꾸지 않습니다. [동작 방식과 제한](docs/guide.md#동작-방식과-제한)

문제가 생기면 [문제 해결](docs/guide.md#문제-해결)을 먼저 확인하고, 해결되지 않으면 [이슈](https://github.com/kkkkiro/RelayDeck/issues)로 알려 주세요. 이슈에는 이메일 주소나 조직 ID 같은 계정 정보를 적지 마세요.

## 소스에서 빌드하기

Windows x64와 .NET 10 SDK가 설치된 환경에서 저장소 루트의 PowerShell을 엽니다.

```powershell
.\build.ps1
```

검사를 실행한 뒤 `release\RelayDeck.exe`를 만듭니다. 검사는 가상 계정과 테스트 대화만 사용하고 실제 계정에 접속하지 않습니다. 화면 검사용 예시 이미지는 `artifacts\render\`에 저장됩니다.

Windows 대화형 환경에서 창 전환 동작까지 확인하려면 빌드 후 아래처럼 실행합니다. 결과는 `artifacts\Checks` 아래의 각 `result.log`에 기록됩니다.

```powershell
.\tests\Checks\bin\Release\net10.0-windows\win-x64\Checks.exe relay-smoke desktop-keep
```

마지막 인수는 `desktop-preflight`, `desktop-manage`, `desktop-keep`, `desktop-switch`, `desktop`, `grants`, `help`, `independent`, `external`, `settings`, `rename`, `switch`, `reset`, `cancel`, `disabled`, `throttle`, `empty`, `reset-batch`, `guides` 중 하나입니다.

`Checks.exe guides`는 모델 가이드 검사만 실행합니다. `Checks.exe relay-smoke guides`는 모델 가이드 창을 띄워 공식 가이드 채우기와 문구 고르기를 가짜 문서 페이지로 확인합니다. 실제 Claude Code로 확인하려면 `Checks.exe guide-live <폴더>`로 가이드 수신부를 띄웁니다. 그 폴더의 `ModelGuides`에 가이드 파일을 두고 `settings.json`의 내용을 `claude --settings`에 넘기면 되고, Desktop과 같은 방식으로 확인하려면 그 폴더의 `GuidePlugin` 경로를 `CLAUDE_CODE_PLUGIN_DIRS` 환경 변수에 넣고 `claude`를 실행합니다. 폴더에 `stop` 파일을 만들면 받은 요청 수를 출력하고 끝납니다. 이 확인은 실제 계정의 한도를 사용합니다. `Checks.exe guide-fill <폴더> <projects 폴더…>`는 실제 문서 사이트에서 공식 가이드를 가져와 그 폴더에 채우고, 모델별로 고른 문구와 관찰 횟수를 출력합니다.

| 경로 | 내용 |
| --- | --- |
| [src/RelayDeck](src/RelayDeck) | C# 및 WPF 앱, 계정 관리, 사용량 조회, 세션 연결 |
| [tests/Checks](tests/Checks) | 로그인 분리, 한도 계산, 세션 재개, 설정 이전, 화면 검사 |
| [docs/guide.md](docs/guide.md) | 계정 설정, 세션 공유, 문제 해결 |
| [docs/research/limit-reset-lookup.md](docs/research/limit-reset-lookup.md) | 초기화권 자동 조회 방식 조사와 실계정 검증 기록 |

## 라이선스

[MIT 라이선스](LICENSE)로 배포합니다.
