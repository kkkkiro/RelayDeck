# RelayDeck

여러 Claude Code 계정의 **실행 상태, 잔여 한도와 초기화까지 남은 시간**을 확인하고 로컬 세션을 공유하는 Windows 앱입니다. 기본 실행 방식은 **Claude Desktop**입니다. 설정에서 터미널을 선택하면 계정별 실행과 한도 소진 시 자동 전환도 사용할 수 있습니다.

[Windows x64 실행 파일 받기](https://github.com/kkkkiro/RelayDeck/releases/latest/download/RelayDeck.exe) · [릴리스 내역](https://github.com/kkkkiro/RelayDeck/releases) · [사용 설명서](docs/guide.md)

![예시 계정 네 개를 사용한 RelayDeck 대시보드. 실행 중인 개발 팀 계정을 초록색으로 강조하고 계정별 잔여율과 초기화까지 남은 시간을 표시합니다.](docs/dashboard.png)

## 시작하기

Windows x64에 [Claude Code](https://code.claude.com/docs/en/setup)와 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10)이 필요합니다. 기본 실행 방식에는 [Claude Desktop과 Claude Code 2.1.285 이상](https://code.claude.com/docs/en/desktop)이 필요합니다.

1. `RelayDeck.exe`를 실행합니다. 기본 Claude Code 설정 폴더가 있으면 자동으로 연결됩니다.
2. **계정 추가**에서 표시 이름을 입력하고 **추가 후 로그인**을 누릅니다. 기본값은 **일반 창 (Chrome 우선)**입니다. Claude 로그인 화면에서 **Google로 계속하기**를 누르면 브라우저에 로그인한 Google 계정을 선택할 수 있습니다.
3. **세션 공유**를 켜면 모든 작업 폴더의 기존 로컬 대화가 연결됩니다. 새 작업은 프로젝트 폴더를 정하고 **앱 열기**를 누르세요. **기존 세션 연결 → 대화 선택 → 이어서**로 기존 대화를 열 수 있습니다.

**Desktop에서는 앱에 로그인된 계정을 사용합니다.** 행을 선택하면 해당 프로필을 통해 Desktop에 작업 폴더나 세션 ID를 전달합니다. Desktop 로그인은 바뀌지 않습니다. 선택한 행의 계정으로 실행하려면 **설정 → 실행 방식 → 터미널 → 적용**을 선택하세요.

Chrome에 이미 Claude가 로그인되어 있으면 계정 선택을 건너뛸 수 있습니다. 기존 로그인을 유지한 채 다른 계정을 추가하려면 **시크릿 창**을 선택하세요. 이미 등록한 행에서는 **••• → 시크릿 창에서 로그인**을 사용하세요. 시크릿 창은 이번 로그인에만 적용됩니다. [계정 추가 화면과 사용법](docs/guide.md#시작하기)

Claude Code가 열려 있는 계정은 상단에 이름이 표시되고 표에서 **● 실행 중**으로 강조됩니다. 여러 세션을 열면 개수도 보여 줍니다. [실행 중인 계정 확인](docs/guide.md#실행-중인-계정-확인)

기본 화면에는 `4일 3시간 남음`, `3시간 20분 남음`처럼 표시됩니다. 정확한 초기화 시각은 막대에 마우스를 올리면 볼 수 있습니다. **설정 → 한도 초기화 표시**에서 **날짜와 시각**을 선택하면 표에 직접 표시됩니다.

한도는 기본 5분 간격으로 조회합니다. **F5**로 바로 확인할 수도 있습니다. **정보 없음**은 Claude Code가 해당 항목을 제공하지 않았다는 뜻입니다.

## 계정을 바꿔 같은 대화 이어가기

**세션 공유**를 켜면 같은 NTFS 볼륨에 있는 계정들의 로컬 대화 파일을 하드 링크로 연결합니다. Desktop의 **기존 세션 연결** 창은 모든 작업 폴더를 기본으로 조회합니다. 터미널에서는 `/resume` 목록에서 **Ctrl+A**를 눌러 모든 프로젝트를 볼 수 있습니다. [Claude Code 세션 관리](https://code.claude.com/docs/en/sessions)

작업 폴더마다 선택한 대화를 기억합니다. 열려 있는 세션은 기존 창에서 먼저 닫으세요. 터미널 모드에서 다른 계정으로 전환하려면 기존 터미널에서 `/exit`로 종료한 뒤 해당 계정의 **이어서**를 누르세요. [연결 및 해제 방법](docs/guide.md#같은-세션을-다른-계정에서-이어가기)

**연결된 대화는 하나의 파일입니다.** 한 계정으로 이어 쓴 내용이 다른 계정에도 보입니다. 로그인, 설정과 프로젝트 메모리는 각각 유지됩니다.

자동 전환은 터미널 모드에서만 작동합니다. **설정 → 실행 방식 → 터미널**을 선택하고 **공유 세션 → 한도 소진 시 다른 계정으로 자동 전환**을 켜세요. 로그인한 계정을 2개 이상 선택하고 **적용**을 누른 뒤 공유 세션을 실행하세요. 대시보드는 열어 두세요.

**전환 우선순위**에서 **잔여율이 높은 순**(기본값) 또는 **초기화가 빠른 순**을 선택할 수 있습니다. 초기화가 빠른 순은 사용 가능한 계정 중 다음 초기화까지 남은 시간이 가장 짧은 계정을 선택합니다. [두 방식의 비교와 예시](docs/guide.md#전환-우선순위)

Claude Code에서 한도 오류가 발생하면 실제 소진 여부와 다른 계정의 잔여율을 다시 확인합니다. 전환 전 5초 동안 취소할 수 있습니다. 이전 터미널이 종료되면 다음 계정으로 같은 세션을 열고 작업 재개를 요청합니다. 자세한 조건은 [자동 전환 사용법](docs/guide.md#한도-소진-시-자동-전환)을 확인하세요.

이전 대화와 도구 실행 결과가 다음 계정의 요청에 포함될 수 있습니다. 개인용과 업무용 자료를 분리하려면 세션 공유를 끄세요. [Anthropic 이용약관](https://www.anthropic.com/legal/consumer-terms)과 소속 조직에서 자동 사용 및 대화 공유를 허용하는 계정에만 사용하세요.

## 데이터와 호환성

- 로그인은 Claude Code가 처리합니다. RelayDeck은 각 계정에 별도 `CLAUDE_CONFIG_DIR`를 지정합니다.
- 앱 설정은 `%LOCALAPPDATA%\RelayDeck\dashboard.json`에 저장합니다. 이전 버전의 설정이 있으면 최초 실행 시 계정 및 대화 경로를 가져오고 원본을 유지합니다.
- 사용량은 모델 프롬프트 없이 Claude Code의 실험적 `get_usage` 요청으로 가져옵니다. CLI 2.1.310에서 확인했으며, 응답 형식이 바뀌면 조회 기능에 영향을 줄 수 있습니다.

## 소스에서 빌드하기

Windows x64와 .NET 10 SDK가 설치된 환경에서 저장소 루트의 PowerShell을 엽니다.

```powershell
.\build.ps1
```

기본 검사는 가상 계정과 테스트 대화로 실행합니다. 성공하면 `release\RelayDeck.exe`가 생성됩니다. 화면 검사용 예시 이미지는 `artifacts\render\`에 저장됩니다.

Windows 대화형 환경에서 빌드 후 `tests\Checks\bin\Release\net10.0-windows\win-x64\Checks.exe relay-smoke desktop`으로 창 없는 Desktop 호출과 세션 ID 전달을 확인합니다. 마지막 인수는 `desktop`, `links`, `independent`, `external`, `settings`, `rename`, `switch`, `reset`, `cancel`, `disabled`, `throttle`, `empty` 중 하나입니다. 검사에는 임시 프로필과 모의 실행 파일을 사용합니다. 결과는 `artifacts\Checks` 아래 `result.log`에 기록합니다.

| 경로 | 내용 |
| --- | --- |
| [src/RelayDeck](src/RelayDeck) | C# 및 WPF 앱, 계정 관리, 사용량 조회, 세션 연결 |
| [tests/Checks](tests/Checks) | 로그인 분리, 한도 계산, 세션 재개, 설정 이전, 화면 검사 |
| [docs/guide.md](docs/guide.md) | 계정 설정, 세션 공유, 문제 해결 |

이 프로젝트는 개인이 만든 비공식 도구입니다.
