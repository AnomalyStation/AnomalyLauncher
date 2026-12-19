# Security policy

The launcher downloads and starts programs on players' computers, and the hub holds their accounts. A security bug can hurt
players, so please report it privately, not in a public issue.

## Reporting a vulnerability

- **Preferred:** open a private report on GitHub: the repository's **Security** tab, then **Report a vulnerability**.
  Only the maintainers can see it.
- **Or:** write to a maintainer directly on our [Discord](https://discord.com/invite/3QYKDaWVX3). Don't post the details in
  public channels.

Please include what the problem is and what an attacker can do with it, the steps to reproduce it, and the launcher's version
(Settings tab) or the commit.

We will answer within a week, tell you whether we can reproduce it, and keep you updated until it is fixed. When the fix is
released we credit you in the release notes, unless you prefer to stay anonymous.

## What counts

Yes, please report:

- a way to make the launcher run, install or overwrite a program the project did not sign without asking the player, or to
  write files outside its own folders;
- a way to make the launcher update itself to a build the project did not sign;
- a way to log in as another player, take over an account, or learn a player's password, email or login token;
- a way to crash the hub or make it use unbounded memory or CPU.

Not security bugs (open a normal issue instead):

- a game server you chose to join offering an unofficial game build: the launcher warns and asks first, on purpose.

## Supported versions

Only the newest release and `main` get security fixes. The launcher updates itself to the newest release on start.
