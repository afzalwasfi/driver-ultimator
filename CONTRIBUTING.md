# Contributing

Thanks for helping with Driver Ultimator. Bug reports, driver-matching reports and pull requests are welcome. Please follow the [Code of Conduct](CODE_OF_CONDUCT.md), and report security problems privately as described in [SECURITY.md](SECURITY.md).

## Build and test

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) (`global.json` asks for 10.0.100 or a newer feature band).

```bash
dotnet build
dotnet test

# Try the app with sample data; it never scans or changes your system
dotnet run --project src/DriverUltimator.App -- --demo
```

Warnings are errors and nullable reference types are on, so the build must finish with no warnings. CI builds and tests in Release on Windows and Ubuntu for every pull request.

Release packages, only if you need them:

- Windows: `./build.ps1` runs the tests, then writes the installer, the portable zip and `SHA256SUMS-windows.txt` to `dist\`. It needs [Inno Setup 6](https://jrsoftware.org/isdl.php). `-SkipTests` skips the tests; `-Version 1.2.3` overrides the version.
- Linux: `bash packaging/linux/build-linux.sh [version]` writes the `.deb`, the AppImage and `SHA256SUMS-linux.txt` to `dist/`. It needs `dpkg-deb`, `curl` or `wget`, and `sha256sum`.

The version comes from `<Version>` in `Directory.Build.props`.

## Tests

- Tests use xUnit v3 and live in `tests/DriverUltimator.Tests`, grouped by area (`Engine`, `Search`, `Sources`, `Platform`, `Infrastructure`).
- Name tests as plain sentences with underscores, e.g. `One_failure_does_not_stop_the_batch`.
- Parsers are tested against real excerpts of vendor catalogs and tool output in `tests/DriverUltimator.Tests/Fixtures`. Add a trimmed real excerpt for any new format.
- Tests must not reach vendor servers or change the system: use the fakes in `WindowsTestDoubles.cs` and `LinuxTestDoubles.cs`.

## Commits

Use [Conventional Commits](https://www.conventionalcommits.org/): `type(scope): summary`, with a lower-case, plain-English summary and a body that says why.

- Types: `feat`, `fix`, `perf`, `refactor`, `test`, `docs`, `build`, `ci`, `chore`.
- Scope is optional and names the area, e.g. `search`, `lenovo`, `engine`, `ui`.
- Example: `fix(search): match a Lenovo model number against the name, not a machine type`.

Keep a pull request to one topic, and target `main`.

## Driver sources: official only

This rule has no exceptions:

- A new source must use the hardware or PC maker's own catalog, API or download servers, or the Microsoft Update Catalog, fwupd/LVFS or the distribution's repositories. Third-party driver sites, driver-pack sites and mirrors are never accepted, and neither is Windows Update.
- Checksums and signatures are required. A download must match the checksum the vendor's catalog publishes, and on Windows its Authenticode signer must be the vendor the source expects. A failed check stops that install. Where a vendor publishes no checksum, as with NVIDIA, the signer check is the minimum.
- Firmware and BIOS updates may be listed but are never pre-selected.
- Add the source to the table in the README's "Where drivers come from" section.

## Design

UI changes follow [docs/DESIGN.md](docs/DESIGN.md): its colors, type, components and principles, such as one primary action, never color alone, plain sentence-case wording and full keyboard support. [docs/PRODUCT.md](docs/PRODUCT.md) describes who the app is for and what it promises. Attach screenshots of UI changes in light and dark themes (`--theme light`, `--theme dark`).

## Code style

`.editorconfig` holds the full rules. In short:

- File-scoped namespaces, 4-space indents, braces on their own lines, LF line endings.
- `using` directives outside the namespace, `System` first.
- Private fields are `_camelCase`; types, methods and properties are PascalCase; interfaces start with `I`.
- Write comments only where they explain why, not what.
- Match the code around you.
