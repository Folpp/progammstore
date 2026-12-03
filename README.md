# ProgramHub

ProgramHub is a local-first desktop catalog for publishing and running Windows programs. It uses Avalonia UI, .NET 10, SQLite, and EF Core. The client can also connect to the optional ASP.NET Core API.

## Requirements

- .NET 10 SDK
- Windows x64 for the desktop client and native program runner

## Build and run

```powershell
dotnet restore ProgramHub.slnx
dotnet run --project Client.Avalonia/Client.Avalonia.csproj
```

To run the optional API locally:

```powershell
$env:ProgramHub__JwtKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet run --project Server.Api/Server.Api.csproj
```

The API stores its local database and program files under `Server.Api/data` unless configured otherwise. Keep JWT signing keys and user data out of source control.

## Publish the desktop app

```powershell
dotnet publish Client.Avalonia/Client.Avalonia.csproj -p:PublishProfile=WindowsSingleFile -o artifacts/win-x64
```

## Test executable fixture

`TestProgram` is a small self-contained Windows x64 program for exercising ProgramHub's `.exe` upload, launch, process output, and stop flow.

```powershell
dotnet publish TestProgram/ProgramHubTestProgram.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/test-program
```

## Project layout

- `Client.Avalonia` — desktop UI and dependency injection
- `Client.Core` — application services, validation, and program runners
- `Client.Data.Local` — SQLite and local storage implementations
- `Client.Data.Remote` — HTTP API client implementations
- `Shared.Contracts` — request and response models shared by client and server
- `Server.Api` — optional ASP.NET Core API
- `Tests` — automated tests and runner fixtures
- `TestProgram` — small publishable `.exe` fixture
