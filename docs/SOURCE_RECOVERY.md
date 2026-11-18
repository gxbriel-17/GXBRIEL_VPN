# Source Recovery, 2026-10-16

`MainViewModel.cs` was found to contain 242,239 NUL bytes. Other source files
passed the same integrity scan. The cause has not been established.

The corrupt file and the last-good DLL/PDB are preserved under
`artifacts/source-recovery/preserved`. The original DLL SHA-256 is
`a25dfbb409b76b596d800e4f7c061f2d654f302eba51d0bbdcb4bbceb515af3c`.
REA classified it as a managed CIL assembly, MVID
`10aa6288-f4bd-42c5-9575-a029d58995d2` (Evidence
`ev_c470da53788772971368cef6cf56c1174d939068ac884e35eaaad112bac91713`).

Local history yielded an older complete source plus partial subsequent edits,
not a complete latest source. The matching PDB contains document hashes but no
embedded source. The five model classes were therefore reconstructed from the
last-good DLL using ILSpy 11.1.0.9782. Generated MVVM properties/commands were
removed and regenerated from retained attributes; partial change hooks were
restored. Compiler-created collection wrappers were replaced with arrays.

This is a source reconstruction, not byte-exact recovery. Original comments,
some local names and formatting are not recoverable from the assembly. API
shape checks, compilation and regression/UI tests do not prove full behavioral
equivalence. Explicit core-maintenance improvements made after recovery are
intentional changes.

Before each package build, `Save-SourceCheckpoint.ps1` now rejects empty or
NUL-containing source and saves a content-addressed local source ZIP under
`artifacts/source-checkpoints`. Checkpoints contain code, not user databases.
The runnable application, setup and portable package do not depend on recovery
tools, ILSpy, REA or a locally installed SDK.
