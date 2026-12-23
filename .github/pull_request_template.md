## What and why

<!-- What does this change, and why is it needed? Link the issue it fixes, e.g. "Fixes #12". -->

## How it was tested

<!-- Tests added or changed, and anything you checked by hand (platform, PC model, demo mode). -->

## Checklist

- [ ] `dotnet build` passes with no warnings and `dotnet test` passes.
- [ ] Commits follow [Conventional Commits](https://www.conventionalcommits.org/), e.g. `fix(lenovo): ...`.
- [ ] New or changed parsing is covered by tests, using real catalog excerpts in `tests/DriverUltimator.Tests/Fixtures` where it reads vendor data.
- [ ] Any new driver source uses official vendor servers only, and checks the vendor checksum and, on Windows, the Authenticode signer (see [CONTRIBUTING.md](https://github.com/afzalwasfi/driver-ultimator/blob/main/CONTRIBUTING.md)).
- [ ] UI changes follow [docs/DESIGN.md](https://github.com/afzalwasfi/driver-ultimator/blob/main/docs/DESIGN.md), and screenshots are attached.
- [ ] The README is updated if buttons, options or behavior changed.
