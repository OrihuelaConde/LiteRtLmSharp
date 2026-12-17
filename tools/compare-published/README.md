# compare-published

Runs the same case against a published LiteRtLmSharp version and against the source tree. Use it when a
documented behaviour differs from what an earlier version's docs said, to find out which one changed: the
runtime, or only the docs. The review standards (`CODING_STANDARDS.md`) ask for this before a changelog entry
says "Changed" or "Fixed".

## Run a case

Run each variant in its own process, one at a time, with the same model file:

```powershell
dotnet run -c Release --project tools/compare-published/published -- detok C:\models\gemma-4-E2B-it.litertlm cpu
dotnet run -c Release --project tools/compare-published/source -- detok C:\models\gemma-4-E2B-it.litertlm cpu
```

The `published` project uses the packages of the last published version, from nuget.org. To compare with
another version, add `-p:Published=1.3.0`. The `source` project builds the source tree and needs the native
libraries restored (`scripts/restore-natives.ps1`). Both compile the same `Program.cs`.

Each run prints `RESULT` lines. The runtime's own log goes to standard error, so redirect it to a file when
you compare what the runtime prints.

## Keep the comparison fair

- **Use a model file that both versions load.** A version can refuse a newer file: LiteRtLmSharp 1.3.0 does
  not load the Gemma 4 files rebuilt in December 2026.
- **Give each version its own cache.** Two versions rewrite each other's compiled cache. Put a hard link or a
  copy of the model in a separate folder for each version.
- **Run a case more than once before you call a difference a change**, and on the backend the claim is about.

## Add a case

A case is a `case` block in `Program.cs` that prints `RESULT` lines; run `version`, which needs no model, to see which binding a project loaded. Write it with members that exist in the
oldest version you compare, so that one source builds against both.
