# RelayDeck

여러 Claude Code 계정의 **잔여 한도와 초기화까지 남은 시간**을 한 화면에서 확인하고, 원하는 계정으로 작업 폴더를 열 수 있는 Windows 앱입니다. 계정을 바꿀 때는 이전 터미널을 닫고 같은 대화를 이어갈 수 있습니다.

[Windows x64 실행 파일 받기](https://github.com/kkkkiro/RelayDeck/releases/latest/download/RelayDeck.exe) · [릴리스 내역](https://github.com/kkkkiro/RelayDeck/releases) · [사용 설명서](docs/guide.md)

![예시 계정 네 개를 사용한 RelayDeck 대시보드. 계정별 5시간, 전체 주간, 모델별 주간 잔여율과 초기화까지 남은 시간을 표시합니다.](docs/dashboard.png)

## 시작하기

Windows x64에 [Claude Code](https://code.claude.com/docs/en/setup)와 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10)이 필요합니다.

1. `RelayDeck.exe`를 실행합니다. 기본 Claude Code 설정 폴더가 있으면 자동으로 연결됩니다.
2. **계정 추가**에서 새로 로그인하거나 기존 계정의 설정 폴더를 연결합니다.
3. **폴더 선택**으로 프로젝트를 정하고 원하는 계정에서 **실행**을 누릅니다.

기본 화면에는 `4일 3시간 남음`, `3시간 20분 남음`처럼 표시됩니다. 정확한 초기화 시각은 막대에 마우스를 올리면 볼 수 있습니다. **설정 → 한도 초기화 표시**에서 **날짜와 시각**을 선택하면 표에 직접 표시됩니다.

한도는 기본 5분 간격으로 조회합니다. **F5**로 바로 확인할 수도 있습니다. **정보 없음**은 Claude Code가 해당 항목을 제공하지 않았다는 뜻입니다.

## 계정을 바꿔 같은 대화 이어가기

**세션 공유**가 켜져 있으면 작업 폴더마다 선택한 대화를 기억합니다. 기존 터미널에서 `/exit`로 종료한 뒤 다른 계정의 **이어서**를 누르세요. 이미 진행하던 대화는 **기존 세션 연결**에서 선택합니다.

이전 대화와 도구 실행 결과가 다음 계정의 요청에 포함될 수 있습니다. 개인용과 업무용 자료를 분리하려면 세션 공유를 끄세요. 계정 전환은 수동입니다.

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

| 경로 | 내용 |
| --- | --- |
| [src/RelayDeck](src/RelayDeck) | C# 및 WPF 앱, 계정 관리, 사용량 조회, 세션 연결 |
| [tests/Checks](tests/Checks) | 로그인 분리, 한도 계산, 세션 재개, 설정 이전, 화면 검사 |
| [docs/guide.md](docs/guide.md) | 계정 설정, 세션 공유, 문제 해결 |

이 프로젝트는 개인이 만든 비공식 도구입니다.
