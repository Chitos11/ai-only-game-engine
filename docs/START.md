# AI-Only Game Engine for Windows

Extract the entire ZIP. Playing requires .NET 10 Desktop Runtime x64. Creating a project requires the .NET 10 SDK or later.

- Open `Games/Relay/Relay.exe`. Move with WASD or the arrow keys, collect the yellow cores and avoid drones.
- Open `Games/Sunpost/Sunpost.exe`. Use A and D to run and Space to jump. Collect every envelope and reach the red mailbox. F5 saves the game, F9 loads it, and P resumes.
- Use R to restart, M to mute effects, and Esc to close the game.

Create a game from this directory in PowerShell.

```powershell
.\SDK\engine.exe templates
.\SDK\engine.exe new --template starter --name FirstGame --out ..\FirstGame
Set-Location ..\FirstGame
dotnet run -- describe
dotnet run -- verify --replay data/win.json --checks data/checks.json
dotnet run -- play
dotnet publish -c Release -o ..\FirstGame-build
```

Read the generated AGENTS.md before editing. Use [REPORTING.md](REPORTING.md) to file a public engine issue with permission.

## 한국어

압축을 모두 해제한 뒤 Games에서 각 폴더의 실행 파일을 연다. 플레이에는 .NET 10 데스크톱 런타임 x64가 필요하다. 새 게임 제작에는 .NET 10 이상의 SDK를 사용한다. SDK의 `engine.exe new`로 새 프로젝트를 만들고 생성된 AGENTS.md를 AI에게 전달한다. 이슈 등록 절차는 REPORTING.md에 있다.
