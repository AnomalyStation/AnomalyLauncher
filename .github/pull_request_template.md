## What this changes

<!-- What the change does. Link the approved suggestion issue it implements: Closes #... -->

## How it was tested

<!-- The tests you ran or added. Screenshots for anything visible in the launcher (ANOMALY_SCREENSHOTS=<folder> dotnet test tests/Launcher.Tests draws every screen). -->

## Checklist

- [ ] The issue it implements was approved by a maintainer
- [ ] `dotnet build` gives 0 warnings and 0 errors, and `dotnet test` passes
- [ ] A change players can see or do has a line under `## [Unreleased]` in `CHANGELOG.md`
- [ ] A new text is in both `src/Launcher/Lang/en.json` and `ru.json`
- [ ] A change to the hub's API keeps older launchers working, or says why it cannot
- [ ] Nothing the launcher downloads is run, unpacked or trusted before its hash and signature are checked
- [ ] I have read and tested the code I am submitting, including any AI-written parts
