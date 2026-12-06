# 유니티에서 사용할 수 있는 터미널

`https://github.com/Junyong-Cho/UnityTerminal.git?path=/Packages/com.catch.unityterminal`

Unity Package Manager의 **Add package from git URL**에 위 주소를 입력하고, **Window → Terminal**에서 엽니다. 셸 메뉴는 Windows PowerShell 5.1과 PowerShell 7을 제공합니다.

**지원 운영체제:** Windows 10 1809 이상에서 동작합니다. **Linux(Ubuntu 22.04·24.04, Unity 에디터가 공식 지원하는 범위) 지원은 개발 중이며 아직 Unity Linux 에디터에서 검증하지 않았습니다.** 지금 Linux에서 되는 범위는 셸 프롬프트 탭(로그인 셸 `$SHELL`, 없으면 `/bin/bash`)이고, Classic Input Line은 아직 Windows에서만 쓸 수 있습니다(Linux에서 켜 두면 셸 프롬프트로 엽니다). Linux에서는 가상 터미널(PTY), Unity에 들어 있는 C# 컴파일러·Mono로 빌드·실행하는 숨김 호스트, 현재 사용자만 접근할 수 있는 유닉스 도메인 소켓을 씁니다. 탭을 닫으면 그 탭의 터미널 세션에 속한 프로세스가 `nohup`·`disown`으로 돌린 작업까지 모두 끝나며, `setsid`로 따로 세션을 만든 프로세스만 남습니다. 숨김 호스트가 강제 종료되거나 오류로 끝나도 Unity가 이를 알아채고 같은 방식으로 정리합니다. 다만 Unity와 호스트가 함께 끝나면(전원 차단 등) 그 세션이 남을 수 있습니다. macOS는 지원하지 않습니다.

터미널은 여러 개를 열 수 있으며, Unity 에디터 탭(`Terminal`, `Terminal (2)`, ...)으로 나란히 붙습니다. 탭마다 셸·숨김 호스트·대화형 세션이 따로 있습니다. **Window → Terminal (New Tab)** 또는 툴바의 `+` 버튼(창이 좁아 설정이 View 메뉴로 접히면 View → New Tab)은 지금 쓰는 탭과 같은 셸로 새 탭을 열며, 새 탭은 항상 프로젝트 폴더에서 시작합니다. **Window → Terminal**은 마지막에 쓰던 터미널 탭으로 가고, 터미널 탭에서 다시 실행하면 다음 터미널 탭으로 넘어갑니다. 이 동작은 메뉴 항목에 있으므로 단축키 설정(Edit → Shortcuts)에서 어떤 키를 지정해도 같게 동작합니다(패키지 기본 단축키는 없습니다). 탭을 닫으면 그 탭의 셸과 실행 중인 앱만 종료됩니다. 글꼴 크기와 AutoScroll은 모든 탭이 함께 쓰며, 한 탭에서 바꾸면 열린 탭에 모두 적용됩니다. AutoScroll은 기존 입력란 방식의 출력 로그에만 쓰이므로 그 방식으로 시작한 탭에만 보입니다(셸 프롬프트 화면은 원래 터미널처럼 늘 맨 아래를 보여 줍니다). 툴바의 폴더 아이콘을 누르면 작은 팝업에 한 폴더의 하위 폴더 목록이 뜹니다(처음엔 셸의 현재 폴더). 더블 클릭(또는 →)으로 그 폴더로 들어가고, 위쪽 Back(또는 ←·Backspace)으로 프로젝트 폴더까지 올라갑니다. 아래의 Open(또는 Enter)은 선택한 폴더를, 선택이 없으면 지금 보고 있는 폴더를 파일 탐색기에서 엽니다. 숨김 폴더(.git 등)는 보이지 않습니다. 셸 프롬프트의 현재 폴더는 화면의 `PS 경로>` 프롬프트에서 읽습니다(프롬프트가 여러 줄로 접혀도 읽습니다). 그래서 `prompt` 함수를 바꿔 이 형식이 아니면 마지막으로 읽은 폴더(처음엔 프로젝트 폴더)에서 시작합니다. 또 같은 위치에 공백 하나만 다른 폴더(예: `ab한글`과 `ab 한글`)가 함께 있고 그 공백이 화면 줄 끝에 걸리면 이웃 폴더에서 시작할 수 있습니다. 이때 선택 없이 Open을 누르면 그 폴더가 열리므로 아래쪽 Open 경로를 확인합니다. 이 버튼은 창이 좁아 설정이 View 메뉴로 접혀도 툴바에 남습니다. Unity는 보이는 창만 갱신하므로, 같은 자리에서 뒤에 가려진 탭은 다시 앞에 나올 때 그동안의 출력을 한꺼번에 가져옵니다(셸과 앱은 그동안에도 계속 실행됩니다).

**검증 환경:** Unity 6000.3.28f1, Windows 11. `package.json`에 적힌 최소 버전(2020.3)은 사용 API가 존재하는지만 확인했으며, 한글 입력과 재컴파일 후 세션 복원 같은 동작은 해당 버전에서 아직 검사하지 않았습니다.

**저전력 환경 주의:** 노트북을 배터리로 쓰거나 Windows 절전·효율 모드처럼 전력을 아끼는 상태에서는 키를 누른 뒤 화면에 나타나기까지 지연(입력 렉)이 생길 수 있습니다. 터미널은 입력이 오가는 동안 Unity 에디터 갱신을 유지하고 Windows 타이머 정밀도를 높여 지연을 줄이지만, 운영체제가 Unity의 CPU 사용이나 타이머를 제한하면 그 효과가 줄어듭니다. 지연이 느껴지면 전원을 연결하거나 Windows 전원 모드를 성능 우선으로 바꾸고, Unity의 **Edit → Preferences → General → Interaction Mode**를 **No Throttling**으로 바꿔 봅니다.

셸 메뉴에서 **Windows PowerShell 5.1**과 **PowerShell 7**을 구분해 선택할 수 있습니다. 창을 열 때 PowerShell 7을 확인하며, 실제로 실행 가능한 7 버전이 있을 때만 선택지가 표시됩니다. 저장된 선택이 없으면 **7을 우선 사용하고, 없으면 5.1로 시작**합니다. 직접 선택한 셸은 유지하며, 저장된 7 버전을 찾지 못하면 해당 실행에서는 5.1로 복귀합니다. 일반 명령과 Codex 실행 모두 선택한 버전을 사용합니다. 설치 상태가 바뀌면 터미널 창을 다시 열어 갱신합니다.

**셸 프롬프트로 시작:** 터미널 창을 열거나 Restart·셸 변경을 하면 선택한 PowerShell이 외부 터미널과 같은 대화형 화면으로 바로 열립니다. 프롬프트가 열리기 전(숨김 호스트 시작·빌드 중)에는 "시작 중" 안내만 보입니다. Tab 완성, ↑/↓ 명령 기록, 명령 색 표시와 추천은 PowerShell(PSReadLine)이 직접 처리하며, `claude`·`codex`·`wsl` 같은 프로그램도 이 화면 안에서 그대로 실행됩니다. `exit`를 입력하면 다른 터미널 탭이 열려 있을 때는 그 터미널을 닫고, 마지막 하나일 때는 새 PowerShell 프롬프트를 바로 다시 엽니다. 아무것도 입력하기 전에 시작 3초 안에 셸이 스스로 종료되면 닫지 않고 다시 열어, 실행할 수 없는 셸을 아래 연속 종료 검사로 잡습니다. 입력한 뒤의 종료는 바로 `exit`해도 사용자 종료로 처리합니다. 여러 탭이 동시에 종료돼도 마지막 하나는 닫지 않고 새 프롬프트를 엽니다. Shift+Enter는 외부 터미널(Windows Terminal)처럼 앱이 요청한 방식으로 보냅니다. Claude처럼 kitty 키보드 프로토콜을 켠 앱(`CSI > 1 u`)에는 `CSI 13;2u`로 보내 줄바꿈되며, 실행 위치(셸 프롬프트 안, WSL 안)와 관계없이 적용됩니다. kitty 규격대로 기본 화면과 전체 화면(대체 화면)은 이 설정을 따로 가지므로, 전체 화면 앱이 켠 설정은 그 앱이 나가면 사라지고 원래 화면의 설정이 돌아옵니다. PowerShell(PSReadLine)·Codex처럼 이 프로토콜을 켜지 않은 앱에는 Shift를 구분할 수 있는 Win32 입력 시퀀스로 보냅니다. Claude는 Windows Terminal 안(`WT_SESSION` 환경 변수가 있을 때)에서만 이 프로토콜을 켜므로(전체 화면·클래식 렌더러 모두), 터미널은 셸을 시작할 때 `WT_SESSION`을 설정하고 WSL에도 전달합니다(`WSLENV`). Unity가 Windows Terminal에서 실행돼 이미 값이 있으면 그 값을 그대로 씁니다. 앱이 프로토콜을 끄지 않고 종료되더라도(강제 종료 등) 다음 PowerShell 프롬프트에서 해제되도록, 프롬프트는 시작할 때 PSReadLine 입력 함수에 해제 신호를 추가합니다. 사용자의 `prompt` 함수와 프로필은 바꾸지 않습니다. 입력 없이 시작하자마자 두 번 연속 종료되면(셸을 실행할 수 없는 경우) 다시 열지 않고 툴바에 이유를 표시하며, 이때는 `Restart`를 누릅니다. 이 기능을 넣기 전에 열어 둔 터미널은 이전 호스트를 계속 쓰므로 `Restart`를 한 번 눌러야 새 방식으로 열립니다. 아래 입력란이 있는 기존 방식은 **Tools → Unity Terminal → Classic Input Line**을 켠 뒤 `Restart`하면 쓸 수 있으며, 아래 설명 중 "기본 입력란"·"일반 입력란"에 관한 내용은 이 기존 방식에 해당합니다. 이 메뉴는 켜고 끄는 설정이며 탭을 열지 않습니다. 기존 방식은 숨김 호스트에 입력란 전용 PowerShell(화면 없이 입출력만 주고받는 셸)을 하나 더 띄워 쓰며, 셸 프롬프트로 시작한 탭은 이 셸을 띄우지 않습니다. 설정은 다음에 셸을 시작하는 탭(Restart·새 탭)부터 적용됩니다. 기존 방식에서도 `exit`로 셸을 끝내면 다른 터미널 탭이 있을 때는 그 탭을 닫고, 마지막 하나일 때는 셸을 다시 시작합니다. 명령을 하나도 보내지 않았는데 시작 3초 안에 셸이 끝나면 실행할 수 없는 셸로 보고, 탭을 닫거나 다시 시작하지 않고 종료 메시지를 남깁니다.

CMD·WSL 전용 메뉴는 제공하지 않습니다. 이전에 저장한 선택이 CMD 또는 WSL이면 설치된 PowerShell 7, 없으면 5.1로 시작합니다. WSL과 배포판이 설치되어 있다면 PowerShell 입력란에서 `wsl` 또는 `wsl -d Ubuntu`를 실행합니다. 같은 창이 Linux 대화형 화면으로 전환되며 `exit`하면 기존 PowerShell 화면으로 돌아옵니다. Linux의 경로·Tab 완성·히스토리는 Linux 셸이 처리합니다. `wsl --list`, `wsl --status`, `wsl uname -a` 같은 조회·단발성 명령은 기본 PowerShell 화면에 결과를 표시합니다. `wsl -e bash`, `wsl -e codex`처럼 알려진 셸이나 Codex를 직접 실행하는 경우에도 대화형 화면을 사용합니다. 변수·파이프라인·리디렉션을 포함한 PowerShell 식은 기본 셸에서 그대로 처리합니다.

일반 입력란과 대화형 입력란은 포커스가 있을 때 한글 IME를 활성화하며, 포커스를 잃으면 이전 IME 설정을 복원합니다. 조합 중의 방향키·Backspace·Tab은 조합 편집에 사용합니다. 한글 조합 중 Enter를 누르면 마지막 글자를 확정하고 바로 명령을 제출하므로 Enter는 한 번이면 됩니다. 대화형 화면에서도 확정한 글자와 Enter를 한 번씩 앱에 전달합니다. 일본어·중국어처럼 Enter로 변환 후보를 확정하는 IME에서는 확정하는 Enter를 명령 제출로 전달하지 않으며, 확정 후 Enter를 한 번 더 누르면 제출합니다.

일반 PowerShell 입력란에서 단독으로 입력한 `clear`·`cls`·`Clear-Host`는 Unity 출력 기록을 지웁니다. 콘솔 핸들이 없는 리디렉션 셸에서 `Clear-Host`가 커서 위치를 바꾸며 발생시키는 예외를 피하도록 처리하며, 실행 중인 셸과 변수는 유지합니다. WSL 같은 대화형 화면 안의 명령은 해당 앱이 처리합니다.

Codex CLI가 설치되어 선택한 셸에서 실행 가능하다면, 기존 명령 입력란에 `codex`를 입력합니다. 같은 창이 대화형 화면으로 전환되고 종료 후 원래 명령 입력란으로 돌아옵니다. `codex resume`, `codex login`, `codex --help`도 같은 방식으로 실행합니다. 로그인과 승인은 Codex 화면에서 직접 진행합니다. 대화형 실행에는 Windows 10 1809 이상이 필요합니다.

다른 프로그램도 입력란 옆의 **Interactive** 버튼이나 **Ctrl+Enter**로 대화형 실행할 수 있습니다. 예를 들어 설치된 `claude`, `python -i` 또는 인수를 포함한 실행 경로를 입력한 뒤 이 방법으로 실행하면 됩니다. 특정 프로그램 이름을 추가 등록할 필요가 없으며, 입력한 PowerShell 명령과 따옴표·인수를 그대로 전달합니다. 앱이 끝나면(종료 명령이나 Ctrl+C) 기존 PowerShell로 돌아옵니다. 이 선택은 한 번의 실행에만 적용되므로 다음 명령은 다시 일반 **Enter**로 실행할 수 있습니다. 일반 Enter에서 Codex·WSL을 자동 전환하는 기존 동작도 유지됩니다.

기본 입력란에서는 **Shift+Enter**로 줄을 바꾸고, **Enter**로 작성한 명령 전체를 실행합니다. `if`·함수·반복문·here-string처럼 여러 줄로 이어지는 블록도 Enter 한 번으로 실행되며, 블록 안의 빈 줄은 그대로 유지됩니다. 블록에서 정의한 변수와 함수는 이후 명령에서도 사용할 수 있습니다. **Ctrl+Enter**는 여러 줄 내용도 대화형으로 실행합니다. 입력란 높이는 내용에 맞춰 늘어나며, 여러 줄을 작성하는 동안 위·아래 방향키는 줄 사이에서 커서를 이동합니다. 한 줄 입력의 위·아래 히스토리는 기존대로 동작합니다. 한글 조합 중 Enter는 마지막 글자 확정과 명령 실행을 한 번에 처리합니다. 대화형 화면에서도 Shift+Enter와 일반 Enter를 구분해 앱에 전달하며, 실제 동작은 앱의 키 설정을 따릅니다. 앱이 kitty 키보드 프로토콜을 켰으면 `CSI 13;2u`로 보냅니다(Claude). 그렇지 않을 때 `claude`·`codex`로 시작한 대화형 세션(`wsl -e codex`처럼 WSL로 바로 실행한 경우 포함)에는 두 앱이 모두 줄바꿈으로 처리하는 `ESC CR`(Alt+Enter와 같은 입력)로 보냅니다. Vim이나 셸 같은 그 밖의 프로그램에는 기존처럼 Windows 콘솔 앱이 Shift를 구분할 수 있는 Win32 입력 시퀀스로 보냅니다. `wsl`로 셸에 들어간 뒤 그 안에서 실행한 프로그램은 구분하지 않습니다.

대화형 화면은 기본 셸 화면과 분리됩니다. 실행 중에는 기존 셸 프로세스와 기본 출력 버퍼를 유지하며, 앱이 끝나면 기존 로그·스크롤·입력 커서·선택 상태로 복귀합니다. 대화형 화면의 출력과 정상 종료 메시지는 기본 로그에 합치지 않습니다. 입력란에서 실행한 대화형 명령은 소비되므로 복귀 시 빈 프롬프트가 표시됩니다.

대화형 화면은 방향키, Tab, Enter, Esc, Ctrl+C, Ctrl+V 붙여넣기, Ctrl+Shift+C 복사와 창 크기 변경을 전달합니다. Ctrl+0~9(Shift 조합 포함)는 터미널에 보내지 않고, Unity 단축키 설정에서 그 키에 연결된 메뉴(기본값: Ctrl+1 Scene, Ctrl+2 Game, Ctrl+3 Inspector 등)를 실행합니다. 기본 입력란에서도 같습니다. 마우스로 텍스트를 드래그해 선택하거나 우클릭 메뉴로 복사·붙여넣기할 수 있습니다. 드래그 중 화면 위·아래 가장자리 밖으로 마우스를 옮기면 자동으로 스크롤되어(멀리 벗어날수록 빠르게) 화면 밖의 이전 출력까지 이어서 선택할 수 있고, 버튼을 누른 채 휠을 굴려도 선택이 유지된 채 스크롤됩니다. 대체 화면(alternate screen)을 쓰는 앱은 터미널에 이전 출력 기록이 없습니다. 이런 앱이 마우스 이벤트를 요청하면(Codex 등, DECSET 1000/1002/1003, SGR 1006) 다른 터미널처럼 마우스 누름·끌기·놓기·휠을 앱에 전달하므로, 앱이 직접 선택과 자동 스크롤을 처리합니다. 오른쪽 버튼도 앱에 전달하므로(Codex는 선택한 글을 우클릭으로 복사) 터미널 메뉴는 Shift+우클릭으로 엽니다. Shift를 누른 채 끌면 터미널 자체 선택이 됩니다. 터미널 메뉴의 복사는 터미널 선택이 없으면 화면 전체를 복사하므로 `Copy Screen`으로 표시됩니다. 일반 화면을 쓰는 앱(Claude Code)은 마우스를 요청해도 터미널의 선택·클릭 이동·더블클릭을 그대로 씁니다. 입력 중인 줄을 클릭하면 그 위치로 커서가 이동합니다. 앱마다 마우스 클릭 처리 방식이 달라 클릭 이벤트 대신 ←/→ 키를 보내며, 한글처럼 두 칸인 글자도 한 글자로 계산합니다. 단순 클릭에만 동작하고 드래그(시작 칸으로 되돌아와 놓은 경우 포함)·수식키 클릭에서는 키를 보내지 않습니다. 여러 줄 입력(자동 줄바꿈 또는 줄바꿈 키로 나뉜 줄)에서는 입력의 다른 줄을 클릭하면 ↑/↓로 그 줄로 옮긴 뒤 ←/→로 위치를 맞춥니다. 입력 영역은 Claude Code처럼 위아래가 가로줄(─)로 둘러싸인 영역, 또는 Codex처럼 `❯`·`›` 프롬프트 줄부터 들여쓴 줄까지로 판단하며, 그 밖의 줄(메뉴·출력)이나 입력 영역을 알 수 없는 앱에서는 커서가 있는 줄만 클릭할 수 있습니다. 입력 첫 줄보다 위나 마지막 줄보다 아래로는 ↑/↓를 보내지 않으므로 입력 기록이 불려 오지 않습니다. 단어를 더블클릭하면 그 단어가 선택되며(첫 클릭은 커서를 옮깁니다), 버튼을 누른 채 끌면 처음 단어를 유지한 채 단어 단위로 넓어집니다. 단어는 공백과 괄호·따옴표·쉼표 등으로 나뉘며, 경로와 식별자(`.` `-` `/` `` `:` `_` 포함)는 한 단어로 선택됩니다. 글자 끝보다 오른쪽을 클릭하면 끝에서 멈추며, 커서 오른쪽에 흐리게(SGR 2) 표시된 안내·추천 문구(Claude 빈 입력란 안내와 다음 입력 추천, PSReadLine 예측 등)는 입력으로 보지 않아 클릭해도 →를 보내지 않으므로 추천이 수락되지 않습니다. 입력한 끝 공백은 화면에 빈칸으로 보이므로, 보낸 키(공백·글자 입력, Backspace·Delete, 방향키, Enter 등)로 입력 줄의 커서 위치와 끝 공백 수를 계산해 남아 있는 공백까지만 이동합니다. 앱의 표시는 늦게 올 수 있으므로 화면은 입력이 1초 동안 없을 때만 읽어 보정합니다. 그래서 빈 입력란에서 입력한 직후 1초 안에는 끝 공백까지 이동하지 않을 수 있습니다. 입력이 먹통처럼 보일 때는 우클릭 메뉴의 **Copy diagnostics**로 그 순간의 포커스·한글 조합·선택과 스크롤·마지막 입력과 화면 갱신 시각·호스트 연결 상태를 클립보드에 복사할 수 있습니다. 선택한 글은 앱이 출력을 갱신하거나 Unity가 스크립트를 재로드해도 유지됩니다. 재로드 뒤 화면 크기가 달라 선택 당시 내용을 복원할 수 없으면 선택을 해제합니다. 선택이 있을 때 **Ctrl+C**는 복사하고 선택이 없으면 앱에 중단 신호를 보냅니다. 선택 중에는 선택 당시 화면을 표시하며, 새 입력이나 스크롤·다시 클릭으로 최신 화면으로 돌아갑니다. 툴바에 Clear·Stop 버튼은 없습니다. 앱은 Ctrl+C나 자체 종료 명령으로 끝내고, 응답이 없으면 `Restart`로 세션 전체를 다시 시작합니다. 일반 명령 입력 모드의 Tab 경로 완성과 히스토리는 유지됩니다.

대화형 화면에서도 마우스 휠로 위·아래를 확인할 수 있습니다. WSL 셸처럼 일반 화면을 사용하는 앱에서는 저장된 출력 기록을 스크롤하며, `Shift+PageUp`·`Shift+PageDown`으로 페이지 이동, `Shift+Home`·`Shift+End`로 처음·최신 출력으로 이동합니다. 문자를 입력하면 최신 출력으로 돌아옵니다. 대체 화면을 사용하는 전체화면 앱 중 마우스 입력을 요청한 앱(현재 Codex·Claude 전체 화면 등)에는 휠을 마우스 휠 신호로 그대로 전달하고, 요청하지 않은 앱에는 `PageUp`·`PageDown`으로 전달해 앱이 관리하는 기록을 페이지 단위로 이동하게 합니다. 작은 터치패드 움직임도 누적해서 처리합니다.

대화형 화면의 글자·선택 영역·커서·IME 위치는 같은 칸 좌표를 사용합니다. 글자를 가로로 늘리지 않고 고정폭 폰트로 표시하며, 동적 폰트와 표시 스타일은 Unity 재로드 후 다시 생성합니다. 폰트가 사라졌을 때 기본 가변폭 UI 폰트로 바뀌지 않도록 검사합니다. IME 조합 중에는 Unity의 조합 커서를 사용하고, 그 외에는 앱이 지정한 커서 모양·표시 상태·깜박임을 따릅니다. 세션 시작과 화면 크기 변경에서도 같은 칸 크기로 터미널 행·열 수를 계산합니다.

PowerShell과 Codex·WSL 세션은 별도의 숨김 호스트 프로세스에서 실행됩니다. Unity가 C# 코드를 컴파일하고 스크립트를 재로드하는 동안에도 실행과 출력 수집을 계속하며, 재로드 후 창이 같은 프로세스에 자동으로 다시 연결됩니다. 입력 중인 내용, 셸 변수, 화면·커서·스크롤 상태를 유지합니다. 대화형 앱을 종료하지 않아도 변경한 C# 코드가 적용됩니다.

처음 실행할 때 Windows 기본 제공 PowerShell과 .NET Framework 컴파일러로 호스트를 빌드하고 `Library/UnityTerminal/Host`에 캐시합니다. 별도 SDK 설치나 다운로드는 필요하지 않으며, 통신은 현재 Windows 사용자만 접근 가능한 로컬 명명된 파이프를 사용합니다. `Restart`·셸 변경·터미널 창 닫기는 해당 창의 전체 세션을 종료합니다. Unity 종료 시에도 호스트와 프로세스 트리를 정리합니다. Unity를 완전히 종료한 뒤의 세션 복원은 지원하지 않습니다.

**링크 열기:** 터미널 출력의 `http://`·`https://` 주소를 **Ctrl+클릭**하면 기본 브라우저로 엽니다. 일반 셸 출력과 Claude·Codex 같은 대화형 화면 모두 해당합니다. 그냥 클릭은 지금처럼 선택·클릭 이동에 쓰이고, 마우스를 받는 앱(Codex)에서도 Ctrl+클릭한 주소는 앱에 보내지 않고 터미널이 엽니다. 두 화면 모두 Ctrl을 누른 채 주소 위에 마우스를 올리면 주소 전체에 밑줄과 손 모양 커서가 표시됩니다. 앱이 여러 줄로 나눠 그린 긴 주소는 한 주소로 이어서 엽니다. 주소 끝의 마침표·쉼표와 짝이 없는 닫는 괄호는 주소에서 제외합니다.

**진단 캡처:** 터미널이 먹통처럼 보이는 등 문제가 생기면 그 상태에서 **Tools → Unity Terminal → Capture Diagnostics**를 실행합니다. 프로젝트의 `Logs/UnityTerminal/diagnostics-<시각>.txt`에 그 순간의 내부 상태를 저장하고, 경로를 Console에 출력하며 클립보드에 복사합니다. **Open Diagnostics Folder**로 폴더를 열 수 있습니다. 저장 내용은 다음과 같습니다.

- 각 터미널 창의 상태: 포커스·크기·셸·작업 경로·입력 중인 내용, 기본 셸 연결과 최근 출력 200줄
- 대화형 세션: 시작 명령, 앱 프로세스, 호스트 연결(대기 입력·마지막 교환 시각·재연결 횟수)
- 대화형 화면: 포커스·한글 조합·선택과 스크롤 상태, 최근 입력 처리 기록 256건(키가 앱에 전달됐는지, 포커스를 되찾았는지), 화면과 스크롤백 텍스트
- 호스트 프로세스: Unity에서 받은 최근 명령 300건, 앱의 최근 원본 출력 64KB(ESC 등 제어 문자 표시), 앱 입력 쓰기·출력 읽기 진행(대기 중인 입력, 마지막 쓰기·읽기 시각), Unity 연결 여부, 명령 처리나 메인 루프가 멈춘 경우 그 명령과 경과 시간. 호스트가 멈춘 상태여도 별도 스레드가 응답합니다
- 마지막 스크립트 재로드 이후의 Unity 오류·예외

화면에 표시된 내용이 그대로 들어가므로 공유하기 전에 확인하세요. 파일은 최근 20개만 남깁니다. 호스트 정보는 이 기능이 들어간 버전의 호스트에서만 기록되므로, 업데이트 전에 시작한 세션은 **Restart** 후 사용합니다.

**호스트 빌드 제약:** 호스트는 `Host~/Build-Host.ps1`이 Windows PowerShell 5.1(`powershell.exe`)의 `Add-Type`으로 컴파일합니다. Linux에서는 `Host~/Build-Host.sh`가 Unity 설치본(`EditorApplication.applicationContentsPath`)의 C# 컴파일러와 Mono 클래스 라이브러리로 컴파일하고, Unity의 Mono로 실행합니다. 터미널에서 PowerShell 7을 선택해도 빌드는 항상 5.1로 하며, 이 컴파일러는 **C# 5 문법까지만** 지원합니다. 따라서 호스트와 공유하는 `ShellSession.cs`, `ShellCatalog.cs`, `TerminalPlatform.cs`, `ConPtySession.cs`, `TerminalScreen.cs`, `TerminalBuffer.cs`, `AnsiParser.cs`, `TerminalHostProtocol.cs`와 `Host~/TerminalSessionHost.cs`에는 문자열 보간(`$"..."`), `?.`·`??=`, `nameof`, 식 본문 멤버, 패턴 매칭 같은 C# 6 이후 문법을 쓰면 안 됩니다. `async`/`await`는 사용할 수 있습니다. Unity 쪽 컴파일은 성공하고 호스트 빌드만 실패하므로, 공유 파일을 고친 뒤에는 터미널 창을 다시 열어 호스트가 새로 빌드되는지 확인합니다. 공유 파일을 추가하거나 빼면 `Build-Host.ps1`의 컴파일 목록과 `Editor/HostedTerminalSession.cs`의 캐시 해시 목록을 **함께** 수정합니다. 해시 목록에서 빠진 파일은 내용이 바뀌어도 캐시된 예전 호스트가 계속 쓰입니다.

실제 기능은 `Packages/com.catch.unityterminal/Editor`에 있습니다.

| 파일 | 역할 |
| --- | --- |
| `UnityTerminalWindow.cs` | Unity 창, 입력, 히스토리, 설정, 프레임별 출력 처리 |
| `HostedTerminalSession.cs` | 호스트 캐시와 셸·대화형 세션의 Unity 연결 |
| `TerminalHostConnection.cs` | 비동기 로컬 통신, 재연결, 미확인 입력의 중복 실행 방지 |
| `TerminalHostProtocol.cs` | 명령과 압축된 출력·VT 화면 상태의 직렬화 |
| `../Host~/TerminalSessionHost.cs` | Unity 재로드와 독립적인 프로세스 수명, 출력 수집과 파싱 |
| `ShellSession.cs` | 셸 프로세스, UTF-8 입출력, 세션별 출력 큐, 프로세스 트리 종료 |
| `ShellCatalog.cs` | 셸 선택 목록, PowerShell 7 비동기 탐색과 버전 확인, 공통 실행 파일 결정 |
| `TerminalBuffer.cs` | 출력 줄과 스타일 저장, 버퍼 제한, Rich Text 캐시 |
| `AnsiParser.cs` | 스트림별 ANSI 상태 유지, 색상과 스타일, CRLF 청크 분할 처리 |
| `PathCompletion.cs` | 커서 위치와 따옴표를 고려한 경로 완성, 프롬프트 경로 인식 |
| `TerminalPlatform.cs` | 운영체제별로 갈리는 지점(가상 콘솔 시작, 프로세스 수명 보호, 명령줄 인수 따옴표)과 컴파일 조건 규칙. 공통 코드는 이 파일을 거쳐 운영체제별 구현을 쓴다 |
| `ConPtySession.cs` | Windows 가상 콘솔, 비동기 입출력 큐, 크기 변경, 프로세스 정리. Windows에서만 컴파일된다 |
| `UnixPtySession.cs` | Linux 가상 터미널(PTY 열기, 새 세션의 제어 터미널로 셸 시작, 입출력, 크기 변경, 세션 전체 종료). Linux에서만 컴파일된다 |
| `TerminalScreen.cs` | 고정 셀 VT 화면, 커서 이동, 대체 화면, 색상, 터미널 질의 응답 |
| `TerminalInput.cs` | Codex·WSL 대화형 명령 인식과 터미널 키·붙여넣기 인코딩 |
| `TerminalComposition.cs` | IME 조합 상태 추적과 조합 확정 키의 중복 전달 방지 |
| `TerminalToolbarLayout.cs` | 창 너비에 따른 툴바 배치. 좁으면 글꼴 크기·AutoScroll(기존 입력란 방식에서만 표시)을 View 메뉴로 접고(폴더 아이콘은 남김) 셸 선택을 줄이며, Restart는 항상 표시 |
| `FolderBrowserPopup.cs` | 툴바 폴더 아이콘의 팝업. 한 번에 한 폴더의 하위 폴더를 보여 주고 더블 클릭·Back으로 이동, Open으로 파일 탐색기에서 연다 |
| `InteractiveTerminalView.cs` | 대화형 화면 표시, 입력·IME 커밋, 선택과 복사 |

일반 출력 큐는 최대 256개 청크, ConPTY 출력 큐는 128개 청크로 제한하며, 가득 차면 읽기 스레드가 소비를 기다립니다. 호스트는 Unity 연결이 없는 동안에도 출력과 VT 화면을 갱신하며, 창에는 변경된 화면 상태를 압축해 전달합니다. 일반 표시 버퍼는 최대 2,000줄, 전체 262,144자, 한 줄 16,384자를 보관합니다. 대화형 화면의 스크롤 기록은 최대 2,000줄이며 Tab 후보는 최대 256개입니다. 대화형 화면의 스크롤 기록은 한 번 보낸 줄을 다시 보내지 않습니다. 창은 자기가 가진 기록 위치를 알리고 호스트는 그 뒤에 생긴 줄과 현재 화면만 보냅니다. 위치가 맞지 않으면(창이 새로 열림, 기록 지움, 창이 처리하지 못한 상태가 많이 쌓임) 기록 전체를 한 번 다시 보냅니다. 새 정보는 메시지 끝에 덧붙여, 이 방식 이전에 시작된 호스트도 편집기 갱신 뒤 그대로 연결됩니다(그 호스트는 기존처럼 512줄을 통째로 보냅니다).

프로젝트 루트에서 다음 명령으로 Unity UI 없이 핵심 코드의 회귀 테스트를 실행할 수 있습니다. Windows PowerShell과 기본 Windows 셸을 사용하며 별도 테스트 패키지는 필요하지 않습니다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./Packages/com.catch.unityterminal/Tests~/Run-CoreTests.ps1
```

파서·버퍼·자동완성만 검사하려면 `-SkipShellTests`를 추가합니다. 전체 검사는 테스트용 셸과 자식 프로세스를 생성하고 종료하므로 `taskkill`을 사용할 수 있는 환경이 필요합니다. 테스트 파일은 `Tests~` 안에 생성한 임시 디렉터리에만 저장하고 검사 후 삭제합니다.

실제 IMGUI 입력 회귀 검사는 `Tests~/TerminalInputRegressionProbe.cs`를 프로젝트의 `Assets/Editor`에 복사한 뒤, 빈 파일 `Temp/RunTerminalInputProbe`를 만들고 Unity의 **Assets → Refresh**를 실행합니다. 임시 창에서 Tab 자동완성, 후보 순환, 이어 쓰기, 후보가 없는 Tab의 입력 영역과 선택 상태를 검사합니다. 결과는 `Temp/TerminalInputProbe.result.txt`에 저장하며 셸은 실행하지 않습니다. 검사 후 `Assets/Editor`에 복사한 스크립트를 삭제합니다.

한글 입력 검사는 `Tests~/TerminalImeRegressionProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalImeProbe` 파일을 만든 뒤 **Assets → Refresh**를 실행합니다. 기본 검사는 두 입력란의 한국어 문자 이벤트와 IME 활성화·복원을 확인합니다. 파일 내용이 `native`이면 Windows에 설치된 한국어 키보드로 실제 조합과, Enter 한 번으로 확정과 제출이 한 번씩만 일어나는지, 조합 중인 글자를 Backspace로 다 지운 뒤 다음 Backspace가 이전 글자를 지우는지도 검사합니다. 본 입력 전에 준비 키로 한글 조합 상태를 확인하고, 영문으로 입력되면 한/영을 전환해 최대 4회까지 다시 시도합니다. 끝내 한글 조합 상태가 되지 않으면 결과를 `NOT READY`로 기록해 제품 실패(`FAIL`)와 구분합니다. 격리된 임시 창에만 키를 입력하고 셸 명령은 실행하지 않습니다. 결과는 `Temp/TerminalImeProbe.result.txt`에 저장하며 검사 후 복사한 스크립트를 삭제합니다.

대화형 표시 검사는 `Tests~/TerminalLayoutRegressionProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalLayoutProbe` 파일을 만든 뒤 **Assets → Refresh**를 실행합니다. 실제 Unity 폰트와 입력 컨트롤로 긴 영문·한글 혼합 행의 끝, 커서와 IME 좌표, 마우스 칸 판정, 커서 모양, 글꼴 크기 변경과 창 크기 변경을 검사합니다. 결과는 `Temp/TerminalLayoutProbe.result.txt`에 저장하며 검사 후 복사한 스크립트를 삭제합니다.

폰트 재로드 검사는 `Tests~/TerminalFontReloadProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalFontReloadProbe`를 만든 뒤 실행합니다. 실제 스크립트 재로드를 한 번 요청합니다. 동적 폰트 소실과 캐시된 스타일의 폰트 소실을 복구하는지, 재로드 뒤에도 영문이 고정폭인지 검사한 후 공백 없는 `ls`와 한글 미리보기를 표시합니다. 확인 후 `Temp/TerminalFontReloadProbe.capture.done`을 만들면 검사 창이 닫히며 결과는 `Temp/TerminalFontReloadProbe.result.txt`에 저장됩니다.

프롬프트와 꺾쇠 표시 검사는 `Tests~/TerminalLiteralTextProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunLiteralTextProbe` 파일을 만든 뒤 **Assets → Refresh**를 실행합니다. 실제 Unity 폰트 렌더러에서 원문과 ANSI 서식 출력의 표시 크기를 비교하며 결과는 `Temp/LiteralTextProbe.result.txt`에 저장합니다. 검사 후 복사한 스크립트를 삭제합니다.

일반 셸 출력의 링크 검사는 `Tests~/TerminalLinkProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalLinkProbe` 파일을 만든 뒤 **Assets → Refresh**를 실행합니다. 실제 버퍼의 서식 텍스트를 터미널과 같은 선택 가능 라벨에 그리고 IMGUI 마우스 이벤트로 Ctrl+클릭해, 색·굵게 서식이나 꺾쇠가 앞에 있는 주소도 클릭한 주소가 열리는지, 주소 밖 빈 곳이나 줄 끝 너머를 누르면 열리지 않는지 검사합니다. 브라우저는 열지 않고 열린 주소만 기록하며 결과는 `Temp/TerminalLinkProbe.result.txt`에 저장합니다. 검사 후 복사한 스크립트를 삭제합니다.

실제 터미널 창의 링크 검사는 `Tests~/TerminalOutputLinkProbe.cs`를 같은 방법으로 복사하고 `Temp/RunTerminalOutputLinkProbe` 파일을 만든 뒤 **Assets → Refresh**를 실행합니다. 셸 없이 실제 `UnityTerminalWindow`를 띄워 출력에 주소를 넣고 같은 주소를 연속으로 Ctrl+클릭해, 두 번째 이후 클릭과 일반 클릭 뒤의 클릭에서도 열리는지, Ctrl을 누른 채 주소 위에 마우스를 올리거나 Ctrl을 누르고 뗄 때 밑줄 표시가 맞게 켜지고 꺼지는지 검사합니다. 결과는 `Temp/TerminalOutputLinkProbe.result.txt`에 저장합니다.

셸 프롬프트 시작 검사는 `Tests~/TerminalShellPromptProbe.cs`를 같은 방법으로 복사하고 내용이 `start`인 `Temp/RunTerminalShellPromptProbe` 파일을 만든 뒤 **Assets → Refresh**를 실행합니다. 실제 터미널 창을 별도 창으로 띄워 셸이 대화형 프롬프트로 열리는지, 입력한 명령이 실행되는지, `exit` 뒤 새 프롬프트가 열리는지(검사 창은 다른 터미널이 열려 있어도 닫히지 않게 설정합니다), 프롬프트에서 Shift+Enter가 PSReadLine 줄 추가로 동작하는지, kitty 키보드 프로토콜을 켜는 대역 프로그램(검사가 Windows PowerShell `Add-Type`으로 `Temp/ShellPromptProbe`에 만듭니다)이 실제 Shift+Enter 키를 `CSI 13;2u`로 받는지, 그 프로그램이 프로토콜을 끄지 않고 종료해도 다음 프롬프트에서 해제되는지(PowerShell 7과 5.1 모두), 시작 대기 중 재로드 뒤에도 프롬프트가 열리는지, 시작 직후 연속 종료에서 재시작을 멈추는지, Classic Input Line 설정과 Restart, 스크립트 재로드 뒤 화면 유지를 검사합니다. 검사 중 스크립트를 한 번 재로드하며, 결과는 `Temp/TerminalShellPromptProbe.result.txt`에 저장합니다. 자기 PowerShell에만 입력하고 끝나면 창을 닫습니다.

대화형 화면과 Windows ConPTY 검사는 다음 명령으로 실행합니다. `-SkipNativeTests`는 화면·키 인코딩만 검사하며, `-CodexSmokeTest`는 설치된 Codex의 시작 화면까지 확인합니다. 모델에 작업 요청을 보내거나 로그인·프로젝트 신뢰 승인을 대신 진행하지 않습니다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./Packages/com.catch.unityterminal/Tests~/Run-InteractiveTests.ps1
```

Linux 코드 검사는 Linux(또는 WSL)에서 .NET SDK 8 이상으로 실행합니다. PTY와 bash의 job control·Ctrl+C·크기 변경·종료 코드, 탭을 닫을 때의 세션 정리(`nohup`·`disown` 포함, `setsid`는 남음), 소켓 경로·폴더 권한·상대방 사용자 확인, 그리고 Linux용으로 빌드한 호스트와 Unity 쪽 연결 코드(연결, 명령 실행, 재연결 뒤 유지, 종료 정리)를 검사합니다. Unity의 Mono가 아니라 .NET으로 실행하므로 Unity Linux 에디터 자체의 검증은 아닙니다. 빌드 결과물은 임시 폴더(`UT_TEST_OUT`으로 바꿀 수 있음)에 두며, HTTPS 개발 인증서·원격 분석·첫 실행 설정을 하지 않습니다.

```bash
bash ./Packages/com.catch.unityterminal/Tests~/Linux/run-linux-tests.sh
```

한글 조합 위치 검사는 열려 있는 Unity 프로젝트에서 `unity command script eval --file Packages/com.catch.unityterminal/Tests~/CompositionAnchorEval.cs`로 실행합니다. 창·셸·입력을 쓰지 않고, 앱이 화면을 다시 그리는 도중(커서 숨김) 상태에서도 조합 글자가 입력 위치에 남는지, 오래 숨긴 커서·화면 전환·크기 변경을 따라가는지 확인합니다.

실제 Unity 창의 Codex 회귀 검사는 `Tests~/InteractiveTerminalGuiProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunInteractiveGuiProbe` 파일을 만든 뒤 **Assets → Refresh**를 실행합니다. 결과는 `Temp/InteractiveGuiProbe.result.txt`에 저장합니다. 읽기 전용 Codex 프롬프트에 문자열을 입력하지만 제출하지 않습니다. 대화형 세션 종료(검사 코드에서 직접 종료)와 자연 종료 후 기존 셸·로그·스크롤·입력 상태 복원, Enter로 실행한 명령의 소비도 검사합니다. 검사 후 복사한 스크립트를 삭제합니다.

공통 대화형 실행 검사는 `Tests~/GenericInteractiveSessionProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunGenericInteractiveProbe`를 만든 뒤 **Assets → Refresh**로 시작합니다. 별도 검사 창에서 실제 Ctrl+Enter·버튼 클릭, 긴 명령과 따옴표, 일반 PowerShell 실행 복귀, 스크립트 재로드 뒤 동일 프로세스·한글 변수 유지를 확인합니다. 결과는 `Temp/GenericInteractiveProbe.result.txt`에 저장하며 검사 후 복사한 스크립트를 삭제합니다. 설치된 Claude CLI의 시작 화면만 확인하려면 `powershell -NoProfile -ExecutionPolicy Bypass -File ./Packages/com.catch.unityterminal/Tests~/Run-GenericCliTests.ps1`를 실행합니다. 이 검사는 작업 프롬프트를 보내거나 로그인·신뢰 승인을 진행하지 않습니다.

여러 줄 편집 검사는 `Tests~/TerminalMultilineRegressionProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalMultilineProbe`를 만든 뒤 **Assets → Refresh**로 시작합니다. 커서·선택 영역에서의 개행, 입력란 높이, 여러 줄 이동·자동완성, 대화형 Shift+Enter 전달을 확인하고 결과를 `Temp/TerminalMultilineProbe.result.txt`에 저장합니다. `InteractiveTerminalGuiProbe`는 실제 Codex 입력란의 줄바꿈도 제출 없이 확인합니다. Claude 입력란이 준비된 환경에서는 `Run-GenericCliTests.ps1 -CheckNewline`으로 빈 입력란의 줄바꿈만 검사할 수 있으며, 초기 설정·인증이 필요하면 입력 검사를 생략합니다. 검사 후 복사한 스크립트를 삭제합니다.

대화형 드래그·복사 검사는 `Tests~/TerminalCopyRegressionProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalCopyProbe`를 만든 뒤 **Assets → Refresh**로 시작합니다. 별도 테스트 창에서 한글·여러 줄 드래그, 출력 갱신 후 선택 유지, 입력 커서 영역의 드래그, 복사 단축키, 선택이 없을 때의 중단 신호, 화면 위·아래로 벗어난 드래그의 자동 스크롤 선택, 버튼을 누른 채 휠 스크롤, 스크립트 재로드 후 선택 복원(이전 저장 형식 포함)을 검사합니다. 실제 CLI에는 입력을 보내지 않으며 결과는 `Temp/TerminalCopyProbe.result.txt`에 저장합니다. 검사 후 복사한 스크립트를 삭제합니다.

PowerShell 7이 설치된 환경에서는 `Tests~/Run-ShellSelectionTests.ps1`로 5.1과 7의 일반/ConPTY 실행 및 한글 입출력을 검사합니다. Unity의 Codex 회귀 검사도 7로 실행하려면 `Temp/RunInteractiveGuiProbe` 파일 내용에 `PowerShell7`을 기록합니다.

세션 유지와 로컬 호스트 검사는 `powershell -NoProfile -ExecutionPolicy Bypass -File ./Packages/com.catch.unityterminal/Tests~/Run-HostTests.ps1`로 실행합니다. 연결이 끊긴 동안의 출력 수집, 같은 프로세스로 재연결, 화면·셸 변수 유지, 미확인 입력의 중복 방지와 종료 시 자식 프로세스 정리를 확인합니다. 임시 실행 파일은 프로젝트 `Temp` 안에 생성하고 검사 후 삭제합니다.

대화형 클릭 이동 검사는 `Tests~/TerminalClickRegressionProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalClickProbe`를 만든 뒤 **Assets → Refresh**로 시작합니다. 메모리 화면에 실제 마우스 이벤트를 보내 커서 줄 클릭의 ←/→ 전달, 다른 줄·드래그(되돌아온 경우 포함)·Shift 클릭·글자 끝 바깥 클릭에서 키를 보내지 않는지, 더블클릭이 한 번만 이동하는지, 입력한 끝 공백까지 이동하는지, 앞 글자를 Delete로 지우거나 공백 바로 앞 글자를 Backspace로 지워도 남은 공백까지 이동하는지, 그 위치의 Delete는 공백 하나를 줄이는지, Backspace로 지운 공백(표시가 늦게 오거나 공백과 Backspace의 표시가 나뉘어 오는 경우 포함)이나 앱이 다시 그린 줄의 이전 위치로는 이동하지 않는지 검사합니다. 단계 사이 간격은 1.2초입니다. 앱은 실행하지 않으며 결과는 `Temp/TerminalClickProbe.result.txt`에 저장합니다. 검사 후 복사한 스크립트를 삭제합니다.

대화형 입력 포커스 검사는 `Tests~/TerminalFocusRegressionProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalFocusProbe`를 만든 뒤 **Assets → Refresh**로 시작합니다. 툴바처럼 대화형 화면 앞에 그려지는 컨트롤 수가 바뀌어도 키 입력이 계속 전달되는지, 사용자가 다른 입력란으로 포커스를 옮기면 그 입력란이 키를 받고 화면을 다시 클릭하면 돌아오는지 검사합니다. 셸 명령은 실행하지 않으며 결과는 `Temp/TerminalFocusProbe.result.txt`에 저장합니다. 검사 후 복사한 스크립트를 삭제합니다.

스크롤 검사는 `Tests~/TerminalScrollProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunTerminalScrollProbe`를 만든 뒤 **Assets → Refresh**로 시작합니다. 별도 창이나 키보드 입력 없이 출력 기록의 이동 방향과 경계, 터치패드 누적, 키보드 이동과 전체화면 앱의 페이지 입력을 검사합니다. 결과는 `Temp/TerminalScrollProbe.result.txt`에 기록하며, 검사 후 복사한 스크립트를 삭제합니다.

실제 Unity 컴파일 검사는 `Tests~/PersistentSessionReloadProbe.cs`를 `Assets/Editor`에 복사하고 `Temp/RunPersistentSessionProbe`를 만든 뒤 **Assets → Refresh**로 시작합니다. Codex와 Ubuntu WSL에서 임시 C# 파일을 두 번 컴파일하고 프로세스 ID, 입력 중인 한글, PowerShell·Linux 변수가 유지되는지 확인합니다. Codex 입력은 제출하지 않습니다. 결과는 `Temp/PersistentSessionProbe.result.txt`에 저장하며, 검사 후 복사한 스크립트와 `Assets/Editor/TerminalCompileMarker.cs`를 삭제합니다.

설치된 Ubuntu에서 실제 WSL 검증은 `powershell -NoProfile -ExecutionPolicy Bypass -File ./Packages/com.catch.unityterminal/Tests~/Run-WslTests.ps1`로 실행합니다. 다른 배포판은 `-Distribution 이름`으로 지정합니다. PowerShell에서 배포판 목록 출력, Linux 진입·프로젝트 경로·Tab 완성·한글 전달, 종료 후 기존 PowerShell 유지 여부를 확인합니다. Unity 화면에서 Codex에 이어 WSL 진입·종료도 검사하려면 `Temp/RunInteractiveGuiProbe` 내용에 `PowerShell7+WSL` 또는 `PowerShell+WSL`을 기록합니다. 이 GUI 검사는 Ubuntu를 사용합니다.

대화형 명령은 현재 폴더에서 별도 PowerShell 프로세스로 실행하므로, 일반 입력 모드 셸에서 정의한 임시 변수·함수는 전달되지 않습니다. 대화형 자동 전환 대상은 `codex`와 WSL 대화형 진입 명령입니다. 그 외 명령은 일반 Enter로 표준 스트림 실행, Interactive 버튼이나 Ctrl+Enter로 대화형 실행을 선택합니다. WSL에서 Codex·Claude를 실행하려면 해당 Linux 배포판에도 각 CLI가 설치되어 있어야 합니다. 일반 입력 모드의 현재 경로 추적은 기본 PowerShell 프롬프트 형식에 의존합니다.
