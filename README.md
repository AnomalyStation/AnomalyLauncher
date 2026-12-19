<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/logo/logo-dark-theme.webp">
    <img src="docs/logo/logo-light-theme.webp" alt="Anomaly Station" width="520">
  </picture>
</p>

<h3 align="center">Launcher</h3>

<p align="center">
  <a href="https://discord.com/invite/3QYKDaWVX3"><img src="https://img.shields.io/badge/Discord-join%20us-5865F2?logo=discord&logoColor=white" alt="Discord"></a>
  <a href="https://www.youtube.com/@AnomalyStation3D"><img src="https://img.shields.io/badge/YouTube-subscribe-FF0000?logo=youtube&logoColor=white" alt="YouTube"></a>
  <a href="https://ko-fi.com/anomalystation3d"><img src="https://img.shields.io/badge/Ko--fi-donate-FF5E5B?logo=kofi&logoColor=white" alt="Donate on Ko-fi"></a>
</p>

<p align="center">
  <a href="https://github.com/AnomalyStation/AnomalyLauncher/actions/workflows/ci.yml?query=branch%3Amain"><img src="https://img.shields.io/github/actions/workflow/status/AnomalyStation/AnomalyLauncher/ci.yml?branch=main&label=CI&logo=github" alt="CI status"></a>
  <a href="https://github.com/AnomalyStation/AnomalyLauncher/releases/latest"><img src="https://img.shields.io/github/v/release/AnomalyStation/AnomalyLauncher?label=release" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/code-MIT-blue" alt="Code license: MIT"></a>
  <img src="https://img.shields.io/badge/Avalonia-12-8B44AC" alt="Avalonia 12">
  <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10">
</p>

## About

The launcher of [Anomaly Station](https://github.com/AnomalyStation/AnomalyStation), a first-person 3D remake of Space
Station 13: accounts, the server list, game downloads and self-updates.

## Download

The latest builds for Windows, Linux and macOS are on the [Releases](https://github.com/AnomalyStation/AnomalyLauncher/releases/latest) page.

## Build and run

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

- `src/Launcher` — the desktop app (Avalonia)
- `src/Hub` — the backend service (ASP.NET Core, SQLite)
- `src/Contracts` — types shared by both

```bash
dotnet run --project src/Hub        # http://localhost:5080
dotnet run --project src/Launcher   # a build without HUB_URL talks to the local hub
dotnet test
```

In Development the hub writes outgoing mail to its console instead of sending it.

## Contributing

Bug reports and suggestions go to [issues](https://github.com/AnomalyStation/AnomalyLauncher/issues). A pull request needs an
approved suggestion first: see [CONTRIBUTING.md](CONTRIBUTING.md). Security issues: [SECURITY.md](SECURITY.md).

## License

- **Code:** [MIT](LICENSE).
- **Art:** the station picture is [CC BY-SA 3.0](LICENSE-ASSETS). The Anomaly Station name and logo are not licensed for
  reuse ([LICENSE-ASSETS](LICENSE-ASSETS)).
- **Third-party:** [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
