[English](README.md) · [한국어](README.ko.md)

# UsageBar for Windows

UsageBar는 Claude, Codex, Agy의 남은 사용 한도를 퍼센트로 보여 주는 Windows 시스템 트레이 앱입니다. C#으로 작성했고 Windows에 기본 포함된 컴파일러로 빌드합니다. macOS용 [returnet/usagebar](https://github.com/returnet/usagebar)를 Windows로 옮긴 것입니다.

UsageBar는 비공식 프로젝트이며 Anthropic, OpenAI, Google과 제휴하거나 이들의 보증을 받지 않았습니다.

![영어, 어두운 테마의 플라이아웃](docs/images/menu-dark-en.png)
![한국어, 밝은 테마의 플라이아웃](docs/images/menu-light-ko.png)

화면의 수치는 예시용으로 만든 값입니다.

## AI 에이전트에게 설치 맡기기

코딩 에이전트에게 저장소 주소를 알려 주고 설치를 부탁하세요.

```text
https://github.com/returnet/usagebarWin 을 이 PC에 설치해 줘.
```

### 에이전트용 설치 절차

PowerShell에서 실행합니다. 관리자 권한, SDK, 패키지 관리자는 필요 없습니다.

1. **컴파일러 확인.** `True`가 출력되어야 합니다.

   ```powershell
   Test-Path "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
   ```

2. **소스 받기.** Documents, Desktop 바깥 폴더에 받습니다. git이 있으면:

   ```powershell
   git clone https://github.com/returnet/usagebarWin.git "$env:USERPROFILE\usagebarWin"
   cd "$env:USERPROFILE\usagebarWin"
   ```

   git이 없으면:

   ```powershell
   $zip = "$env:TEMP\usagebarWin.zip"
   Invoke-WebRequest https://github.com/returnet/usagebarWin/archive/refs/heads/main.zip -OutFile $zip -UseBasicParsing
   Expand-Archive $zip "$env:USERPROFILE" -Force
   cd "$env:USERPROFILE\usagebarWin-main"
   ```

3. **빌드, 설치, 실행.** Windows 시작 시 자동 실행을 원할 때만 `-AutoStart`를 붙입니다. 사용자가 말하지 않았으면 물어보세요.

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   ```

4. **확인.** 첫 명령에 `%LOCALAPPDATA%\UsageBar` 아래의 프로세스가 보여야 합니다. 나머지는 한 번 수집한 뒤 찾은 도구와 결과를 출력합니다.

   ```powershell
   Get-Process UsageBar | Select-Object Id, Path
   $exe = "$env:LOCALAPPDATA\UsageBar\UsageBar.exe"
   Start-Process -Wait $exe -ArgumentList "--fetch"
   & $exe --status | Out-String
   ```

   셸 명령이 끝난 뒤 프로세스가 사라졌다면, 사용자에게 시작 메뉴에서 **UsageBar**를 실행해 달라고 하세요.

5. **사용자에게 알리기.**
   - 트레이 아이콘이 작업 표시줄의 숨겨진 아이콘(**^**)에 있을 수 있습니다. 작업 표시줄로 끌어내면 됩니다.
   - `--status`에서 `cli=(none), app=(none)`인 에이전트는 설치돼 있지 않습니다. 사용자가 원할 때만 설치하세요([요구 사항](#요구-사항)).
   - 로그인은 대화형이라 사용자가 직접 해야 합니다: `claude`(그다음 `/login`), `codex login`, `agy`.

4번에서 실행 중인 프로세스가 확인되면 설치는 끝입니다. `--status` 출력에 `error`가 있는 행은 그 출처 하나를 읽지 못했다는 뜻입니다. [문제 해결](#문제-해결)을 보세요.

## 요구 사항

- Windows 10 1903 이상 또는 Windows 11, 64비트, .NET Framework 4.8(Windows에 포함)
- 모니터링할 에이전트마다 CLI 또는 데스크톱 앱(Claude, ChatGPT/Codex, Antigravity)을 설치하고 로그인하세요. 데스크톱 앱은 CLI가 없을 때만 찾습니다. 둘 다 없는 에이전트는 숨겨집니다.

```powershell
winget install Anthropic.ClaudeCode
winget install OpenAI.Codex
winget install Google.AntigravityCLI
```

UsageBar는 WinGet 링크와 패키지 폴더, `%USERPROFILE%\.local\bin`, `%APPDATA%\npm`, PATH에서 CLI를 찾습니다.

## 빌드, 설치, 실행

```powershell
git clone https://github.com/returnet/usagebarWin.git
cd usagebarWin
.\build.cmd
```

`build.cmd`는 `build.ps1`을 실행하며, 다음을 수행합니다.

1. Windows 기본 `csc.exe`로 `build\UsageBar.exe`를 컴파일합니다.
2. 설치 경로에서 실행 중인 사본을 종료하고 `%LOCALAPPDATA%\UsageBar\UsageBar.exe`를 교체합니다.
3. 시작 메뉴 바로가기를 만듭니다.
4. 트레이에서 UsageBar를 실행합니다.

| 옵션 | 효과 |
| --- | --- |
| `-NoInstall` | `build\UsageBar.exe`만 빌드 |
| `-NoLaunch` | 설치만 하고 실행하지 않음 |
| `-InstallDir "C:\Tools\UsageBar"` | 다른 폴더에 설치 |
| `-AutoStart` | Windows 시작 시 자동 실행 등록(`HKCU\...\Run\UsageBar`) |

**Windows 시작 시 자동 실행**은 앱에서도 켜고 끌 수 있습니다. **업데이트**는 소스를 받은 뒤 `.\build.cmd`를 다시 실행합니다.

### 제거

트레이 메뉴에서 UsageBar를 종료한 뒤:

```powershell
Remove-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name UsageBar -ErrorAction SilentlyContinue
Remove-Item -Recurse -Force "$env:LOCALAPPDATA\UsageBar"
Remove-Item -Force "$([Environment]::GetFolderPath('Programs'))\UsageBar.lnk"
```

## 사용법

- 아이콘 **좌클릭**: 플라이아웃 열기/닫기
- **우클릭**: 열기, 새로 고침, 설정, Windows 시작 시 자동 실행, 종료
- **에이전트 카드를 1.2초 누른 채** 위아래로 끌면 순서가 바뀝니다.
- 플라이아웃에서 `Esc`는 뒤로/닫기, `F5` 또는 `Ctrl+R`은 새로 고침, `Ctrl+Q`는 종료입니다.

![컬러와 단색의 아이콘 모양](docs/images/icons.png)

왼쪽부터 세로 막대, 가로 막대, **최저 %**, **대표 에이전트 %**, 그리고 **페이스 대비 표시**를 켠 두 수치 모양입니다.

**설정** 항목:

- **표시 설정**: 세로 막대 3개, 가로 막대 3개, **최저 %**, **대표 에이전트 %**. 막대는 에이전트별 최저 잔여량입니다. 수치 모양은 에이전트색 또는 경고색 테두리 안에 숫자를 그립니다.
- **컬러 아이콘**: 컬러 또는 단색
- **페이스 대비 표시**(수치 모양): 실제 잔여량과 예상 잔여량의 차이(%p). **+12**는 12%p 여유, **−8**은 8%p 초과 사용입니다.
- **표시할 에이전트**: 끈 에이전트는 표시도 조회도 하지 않습니다.
- **사용금액 분석**: 기본값 켜짐
- **언어**: 자동, English, 한국어
- **재조회 간격**: 기본값(열 때 60초, 평소 300초)의 0.5~2배, 10단계

### 화면 읽기

**100%**는 해당 기간의 한도를 아직 쓰지 않았다는 뜻입니다. 막대는 남은 비율만큼 채워집니다. 페이스 눈금은 기간 동안 고르게 썼다면 남아 있을 양입니다. **여유 적음**은 잔여량이 15% 이하이거나 페이스 눈금보다 적을 때, **거의 소진**은 5% 이하일 때 표시됩니다.

상단 요약과 아이콘은 에이전트별로 가장 긴 기간만 봅니다(5시간과 주간이 있으면 주간). Agy는 Gemini 한도만 사용합니다.

세션이 잠기거나 연결이 끊긴 동안, 화면 보호기가 동작하는 동안에는 백그라운드 조회를 쉽니다. 7일 동안 켜져 있으면 스스로 다시 시작합니다.

### 요금제와 비용

**Claude [Pro] $86.40 / $2.07 x41.7**은 기록된 토큰을 표준 API 요금으로 계산하면 약 $86.40이고, 그에 대응하는 구독료가 $2.07이라는 뜻입니다. 구독료는 1주치 요금에 주간 한도 사용률과 경과 시간 비율 중 큰 값을 곱합니다. 두 금액은 현재 주간 기간 기준입니다. 주간 리셋 시각을 알 수 없으면 최근 7일을 쓰고 배수는 숨깁니다. 주간 한도가 98% 이상 남았을 때도 배수를 숨깁니다.

이 값은 이 PC의 로그로 추정한 것이며 다른 기기, 세금, 할인은 반영하지 않습니다. **≥**는 최솟값, **–**는 알 수 없음, **계산 중…**은 다음 조회에서 스캔을 이어 간다는 뜻입니다.

| 에이전트 | 기본 월 요금 |
| --- | --- |
| Claude | Pro $20 · Max 5x $100 · Max 20x $200 |
| Codex | Plus $20 · Pro 100 $100 · Pro $200 |
| Agy | Google AI Plus $4.99 · Pro $19.99 · Ultra 5x $99.99 · Ultra 20x $199.99 |

요금을 직접 지정하려면 UsageBar를 종료하고 `%LOCALAPPDATA%\UsageBar\settings.json`에 아래 키를 추가한 뒤 다시 실행하세요. 파일에 설정이 있으면 기존 객체 안에 넣습니다.

```json
{ "claudeMonthlyUSD": 20, "codexMonthlyUSD": 100, "agyMonthlyUSD": 19.99 }
```

## 데이터 출처

- **Claude**: `claude -p /usage`(프롬프트를 보내지 않는 로컬 명령). 실패하면 마지막 성공 결과, 선택 사항인 상태 표시줄 스냅샷, Claude 데스크톱 앱의 사용량 기록 중 가장 최신 것을 씁니다.
- **Codex**: `codex app-server`의 `account/rateLimits/read`. 실패하면 `%USERPROFILE%\.codex\sessions`의 최근 로그를 봅니다.
- **Agy**: `agy usage`(또는 `agy -p /usage`). Antigravity 앱만 있으면 앱의 언어 서버를 잠깐 띄워 localhost로 조회합니다.

### 선택 사항: Claude 상태 표시줄 스냅샷

[영문 README의 스크립트](README.md#optional-claude-status-line-snapshot)를 `%USERPROFILE%\.claude\usagebar-statusline.ps1`로 저장하고, 안내된 `statusLine` 설정을 `%USERPROFILE%\.claude\settings.json`에 합치세요.

## 개인정보

UsageBar는 직접 인터넷에 요청을 보내지 않습니다. 실행하는 CLI와 앱 구성 요소가 각자 로그인과 통신을 처리합니다. 인증 파일은 열지 않습니다.

Claude 스냅샷과 데스크톱 앱 기록을 읽고, Claude 프로젝트 로그, Codex 세션 로그, Agy 대화 DB로 비용을 추정합니다. Agy 요금제 이름을 알기 위해 하루 한 번 이하로 빈 임시 폴더에서 `agy`를 실행하고, 아무것도 입력하지 않은 채 상태 표시줄의 요금제 이름만 읽습니다.

설정은 `%LOCALAPPDATA%\UsageBar\settings.json`, 데이터는 `%LOCALAPPDATA%\UsageBar\cache`에 있습니다. 스캔 캐시에는 파일 경로, 시각, 해시, 토큰 수만 저장하고 대화 내용은 저장하지 않습니다.

## 문제 해결

| 메시지 또는 증상 | 확인할 것 |
| --- | --- |
| 트레이 아이콘이 안 보임 | 숨겨진 아이콘(**^**)을 확인하고, 시작 메뉴에서 **UsageBar**를 실행하세요. |
| 에이전트가 목록에 없음 | CLI와 데스크톱 앱을 모두 찾지 못했습니다. `UsageBar.exe --status`로 확인하세요. |
| **스냅샷 없음** | `claude -p /usage`가 한도를 주지 않았고 스냅샷 파일도 없습니다. 로그인 상태를 확인하세요. |
| **앱에 로그인하세요** | Antigravity 앱에 로그인하세요. |
| **데이터 없음** | 한도 정보가 없습니다. 에이전트를 한 번 사용한 뒤 새로 고침하세요. |
| **시간 초과** / **agy 오류 (n)** | 터미널에서 `agy -p /usage`를 실행해 보세요. |
| **데이터를 읽을 수 없음** | CLI가 실행되고 파일을 읽을 수 있는지 확인하세요. |
| **리셋됨 · 갱신 대기** | 기간이 리셋됐습니다. 다음 조회에 성공하면 갱신됩니다. |
| `--preview`가 비정상 종료 | Windows의 **제어된 폴더 액세스**가 새 프로그램의 Documents 등 쓰기를 막습니다. 다른 출력 폴더를 지정하세요. |

캐시 형식과 내부 구조는 [개발자 문서](docs/DEVELOPMENT.md)를 보세요.

## 라이선스

[MIT](LICENSE)
