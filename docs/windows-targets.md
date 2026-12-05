# Windows targets

How AotAnywhere cross-compiles to `win-x64` / `win-arm64` from Linux and macOS
hosts.

On a Linux or macOS host, `dotnet publish -r win-x64` (or `win-arm64`) normally
stops at the `link.exe` step, since there is no MSVC. The package bridges that
with the `AotAnywhereWindowsLink` MSBuild task, which translates the MSVC-style
link arguments the ILC targets produce and drives `zig cc -target
<arch>-windows-gnu`, which links with lld against the MinGW-w64 (UCRT) import
libraries zig bundles. The MSVC-built NativeAOT runtime libraries link against
the MinGW C runtime through a small glue object the task compiles in (MSVC `/GS`
stack-cookie helpers, MSVC-mangled `operator new`/`delete`, the arm64
`_Interlocked*` out-of-line helpers, and a few marker symbols).

Things to know:

- The output imports the Universal CRT (`api-ms-win-crt-*`), exactly like an
  MSVC-linked NativeAOT binary, so it runs on any stock Windows 10+ system with
  no extra runtime.
- A `.pdb` is produced next to the binary and copied to the publish directory,
  as on Windows.
- `/MERGE` is honored for plain sections — the task renames them in copies of
  the input objects so lld produces the same merged layout as link.exe. The one
  exception is `$`-grouped sections, most visibly ILC's
  `/MERGE:.managedcode=.text` on net10.0 and later: link.exe keeps a merged
  group in `$`-suffix order, lld does not once the group shares an output
  section with other contributors, and the reordering pulls the bootstrapper's
  `.managedcode$A`/`$Z` brackets off the managed code — leaving a managed-code
  range a few bytes wide, which fail-fasts the first GC or exception. Those
  sections are left unmerged, keeping `.managedcode` as its own section (the
  shape .NET 8 emits anyway); the image comes out the same size either way.
- Windows SDK import libraries with no same-named MinGW counterpart are mapped
  to the MinGW library exporting the same functions — currently .NET 11's
  `Synchronization.lib`, linked as `api-ms-win-core-synch-l1-2-0`.
- The `/GS` stack cookie is randomized at startup, mirroring MSVC's
  `__security_init_cookie`. The x64 `__security_check_cookie` is written in
  assembly to keep MSVC's register contract: MSVC-compiled epilogues call it
  with the function's return value already in `rax`, so it may touch only
  `rcx` and flags. A C version clobbered `rax` and corrupted return values
  across the runtime (issues #126 and #127).
- `/OPT:REF` and `/OPT:ICF` (dead-code stripping and identical-code folding)
  are honored with a second link pass — zig cc cannot pass COFF `/OPT` flags
  through, so the task replays the underlying lld-link invocation with the
  flags appended, bringing the size in line with an MSVC link. Paths containing
  spaces are routed through temporary symlink aliases for the pass; the one
  shape that cannot be fixed up is a space in the output *file name* itself
  (renaming after the link would desync the PDB reference embedded in the
  image), which fails the link with a clear error. Set
  `AotAnywhereWindowsLinkOptimize=false` to skip the pass and link without
  `/OPT` (roughly 15% larger output).
- Control Flow Guard (`<ControlFlowGuard>Guard</ControlFlowGuard>`, i.e.
  `/guard:cf`), EH continuation metadata (`/guard:ehcont`) and CET
  shadow-stack compatibility (`/CETCOMPAT`, on by default for x64 on .NET 10)
  are honored in the same second lld-link pass as `/OPT`. The glue supplies
  the load config directory (`_load_config_used`, normally MSVC's
  `loadcfg.obj`) that carries the CFG tables and `/GS` cookie to the loader;
  every Windows cross-link now has one, as an MSVC link does. The
  `windows-hardening.yml` workflow checks on real Windows that the loader
  enables CFG and that it stops an invalid indirect call. Setting
  `AotAnywhereWindowsLinkOptimize=false` skips the second pass, and with it
  these flags.
- On a Windows host the package does nothing for `win-*` RIDs; the SDK's native
  MSVC link (including cross-arch win-x64 ↔ win-arm64 with the right VS
  components) applies.
