# Changelog

What changed in each version of the Anomaly Station launcher, newest first. Versions are `X.Y.Z`: Z for fixes, Y for new
features.

## [Unreleased]

## [0.2.0] - 2026-12-19

### Added

- The game's server for Apple-silicon Macs counts as official: the Versions and Host tabs use it without asking first.
- A Map editor button beside Play in the Versions tab starts the map editor that comes with that version.
- A YouTube link in the header and on the login page; it and Discord show as their logos.
- A Host tab: start a game server on this computer (MetaStation, Tramstation, NorthStar or the deathmatch arena) and play on it with friends. It says when the server is ready, shows its log and the addresses to give friends.
- A Versions tab: every released version of the game, with its notes. Install one and play it without an account, or download its dedicated server.
- "Play without an account" on the login page opens the Host tab.
- A Logs tab: the game's logs by day or the last game, and a button that copies one as a file to attach to a bug report.
- The launcher updates itself: on start it downloads a newer signed version and starts again, keeping your login and settings.

### Changed

- The launcher's window is smaller: it opens at 1024×640 with everything drawn at 80%.
- When the login server is down, the login page says so and points to playing without an account.
- The server list stays empty until you log in, and says how to play without an account.
- The launcher is downloaded and updated from GitHub releases.
- Logging out ends the login on the server as well, and only on this computer.
- The email confirmation link opens a page with a button that confirms.

### Fixed

- "Remember me" no longer forgets the login when the login server is briefly down.
- The "Log in" button after playing without an account no longer forgets a remembered login.
- A long name or Russian no longer pushes Discord and the language list out of a small window, and headings are no longer cut.

## [0.1.0] - 2026-11-21

### Added

- Accounts: register with an email confirmation, log in by name or email, "Remember me", password reset by mail.
- The server list: players, map, mode and round time, favorites, server pictures, and a direct connection by address.
- Joining a server downloads the game it runs, checks it, and starts it already logged in.
- News from the team.
- English and Russian.
- Windows, Linux and macOS (Apple silicon and Intel).
