# Review standards

Rules that a reviewer applies to a change in this repository. They cover judgement calls. What a program can
check is checked by the build and by CI instead: the public API (`PublicAPI.*.txt` and package validation) and
new public members missing from the changelog (`.github/scripts/check-changelog.py`).

## Claims about a published version

The changelog, the package release notes and the docs describe a release against the last version on
nuget.org, never against a state that existed only during development.

- **Every "before" has evidence at the release tag.** A sentence that says "before", "used to", "1.3.0 did" or
  "the docs said" names a behaviour or a statement that exists at the tag of that version. Check it with
  `git show v<version>:<path>`. Search for the idea, not for one word: a statement can use other words.
- **A fix is a fix for someone.** An entry under "Fixed" describes a fault that the published version had. A
  fault that appeared and disappeared during development is not listed.
- **Runtime change or documentation correction.** When a documented behaviour differs from what the docs of
  the published version said, run the case with the published packages and with the current code
  (`tools/compare-published`). The same result with both is a correction of the docs, and the entry says so.
  A different result is a behaviour change and goes under "Changed". An item that was not run with the
  published version says so.
- **Internal mechanisms stay out.** An entry says what a user of the published version sees change. How the
  binding or the runtime gets there belongs in the code comments.

## Measurements

- **A cause needs both sides measured more than once.** One run per side supports "this run took 20 minutes
  and that one 40", not "X made it slower". Shared CI runners vary by a factor of two between runs of the same
  code; `scripts/ci-durations.py` shows the history of a step.
- **A figure names where it comes from.** The runtime version, the model file, the platform and the backend
  go with the number. A figure quoted from an earlier document keeps the version it was measured with.
- **State the scope of a result.** "Measured on win-x64 with gemma-4 E2B" is a result. The same sentence
  without the scope is a claim about every platform and model.

## Public surface

- **Experimental and obsolete members.** A member with `[Experimental]` says in its XML doc why, and its
  diagnostic ID never changes. An `[Obsolete]` member names its replacement and promises no removal version
  unless the maintainer has decided one.
