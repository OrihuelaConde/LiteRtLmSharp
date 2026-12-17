# Contributing to LiteRtLmSharp

Thanks for your interest! Issues and pull requests are welcome. This is an unofficial,
community-maintained binding — see the [README](README.md#license-and-trademarks) for the
trademark disclaimer.

## Where to go

- **Bug in the binding** → open a [bug report](https://github.com/OrihuelaConde/LiteRtLmSharp/issues/new?template=bug_report.yml).
- **Feature idea / API change** → open a [feature request](https://github.com/OrihuelaConde/LiteRtLmSharp/issues/new?template=feature_request.yml)
  **before** writing code, so we can agree on the approach.
- **Questions and help** → [GitHub Discussions](https://github.com/OrihuelaConde/LiteRtLmSharp/discussions).
- **Engine-level problems** (generation quality, crashes inside the native library, model
  support) usually belong upstream in
  [google-ai-edge/LiteRT-LM](https://github.com/google-ai-edge/LiteRT-LM/issues) — this project
  wraps its C API at pinned release tags. If you are not sure where the problem lives, open an
  issue here and we will help triage.

For anything beyond a small fix, please open an issue first. It avoids wasted work on both sides.

## Development setup

Prerequisites: the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and
[PowerShell 7+](https://github.com/PowerShell/PowerShell) (`pwsh`, used by the scripts — works
on Windows, Linux and macOS).

```powershell
git clone https://github.com/OrihuelaConde/LiteRtLmSharp.git
cd LiteRtLmSharp

# Native binaries are NOT committed. Restore them from the `native-v*` GitHub release
# into runtimes/<rid>/native/ (plain HTTPS, no auth needed):
pwsh scripts/restore-natives.ps1          # current platform only
# pwsh scripts/restore-natives.ps1 -All   # every RID
# pwsh scripts/restore-natives.ps1 -Rid android-arm64

dotnet build LiteRtLmSharp.slnx
dotnet test
```

`LiteRtLmSharp.slnx` (library + tests + packaging) builds with the bare SDK. The samples live in
their own solution, `samples/LiteRtLmSharp.Samples.slnx`; the MAUI sample in it needs the MAUI
workloads (`dotnet workload install maui`).

### Model-dependent tests

Tests that load a real model are opt-in via environment variables; without them they are
skipped:

- `LITERTLM_TEST_MODEL` — path to a `.litertlm` file (e.g. from
  [huggingface.co/litert-community](https://huggingface.co/litert-community)).
- `LITERTLM_TEST_BACKEND=gpu` — run them on the GPU backend (default `cpu`).
- `LITERTLM_TEST_TOOLS=1` — also run the function-calling tests.
- `LITERTLM_TEST_VISION=1` — also run the image and audio tests (needs a multimodal model such as
  gemma-4-E2B-it).
- `LITERTLM_TEST_BENCH=1` — also run the speculative-decoding A/B benchmark.
- `LITERTLM_TEST_EMBEDDING_MODEL` — path to an embedding model (e.g.
  `embeddinggemma-2-text-270m.litertlm`) for the embedding engine and `IEmbeddingGenerator` tests.

The LoRA tests and the speculative-decoding test on a model without a drafter also need upstream's LoRA
test artifacts next to the `LITERTLM_TEST_MODEL` file: `test_lm_lora.litertlm`,
`test_lora_rank32_f16_all_ones.tflite` and `test_lora_rank32_f16_all_twos.tflite`, from
`runtime/testdata` in the LiteRT-LM repository at the pinned tag (`model-tests.yml` downloads them).

Run model-backed tests with `--blame-hang-timeout` (for example `--blame-hang-timeout 10m`): a native
hang otherwise outlives the test run and keeps the model loaded.

## Repository layout

| Path | What it is |
|---|---|
| `LiteRtLmSharp/` | The managed library (source-generated P/Invoke over the LiteRT-LM C API) |
| `LiteRtLmSharp.Tests/` | Tests (interop + opt-in model tests) |
| `packaging/` | Per-RID `LiteRtLmSharp.runtime.<rid>` package projects |
| `runtimes/` | Native binaries restored locally by `restore-natives.ps1` (never committed) |
| `samples/` | Console and MAUI sample apps (separate solution) |
| `scripts/` | Dev scripts |
| `assets/` | Sources of the release announcement card |
| `docs/` | [Roadmap](docs/roadmap.md) (status source of truth), [native ABI](docs/native-abi.md), [native build](docs/native-build.md), [packaging](docs/packaging.md), [Android notes](docs/android.md) |

## Guidelines

- **Keep the library AOT- and trim-compatible.** Interop uses source-generated P/Invoke
  (`[LibraryImport]`) and `[UnmanagedCallersOnly]` callbacks — no `[DllImport]` with runtime
  marshalling, no reflection-based code paths.
- **Never commit native binaries or model files.** The natives are Google's official LiteRT-LM
  prebuilts for a pinned release, repackaged by `native-release.yml`
  ([docs/native-build.md](docs/native-build.md)); `scripts/restore-natives.ps1` restores them locally.
- **Don't bump package versions in PRs.** Versioning is handled at release time
  (policy in [docs/roadmap.md](docs/roadmap.md)).
- **Match the existing code style** (file-scoped namespaces, nullable-aware code, naming as in
  the surrounding files). Add or update tests where it makes sense — CI runs build + tests on
  Linux and Windows for every PR.
- **Update the README/docs** when you change user-visible behavior.

## Public API and changelog checks

The build and CI check two things for you:

- **The public API list.** Each managed project has `PublicAPI.Shipped.txt`, the public API of the last
  release, and `PublicAPI.Unshipped.txt`, what is new since then. A public member that neither file lists
  fails the build (RS0016). Add it to `PublicAPI.Unshipped.txt`; your IDE offers the fix, and so does
  `dotnet format analyzers <project> --diagnostics RS0016 --severity info`. Removing or changing a shipped
  member fails the build too (RS0017), and it fails `dotnet pack`, which compares the package with the last
  version on nuget.org.
- **The changelog.** Every new public type, and every new member of a type that already shipped, has to be
  named under `### Added` in the `## [Unreleased]` section of `CHANGELOG.md`. Run
  `python3 .github/scripts/check-changelog.py` (`python` on Windows) to see what is missing.

A reviewer applies the rules in [`CODING_STANDARDS.md`](CODING_STANDARDS.md), which cover what a program can't
check: claims about a published version, and measurements.

## License

By contributing you agree that your contributions are licensed under the project's
[Apache-2.0 license](LICENSE.txt).
