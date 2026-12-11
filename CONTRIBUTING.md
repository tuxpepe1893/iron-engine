# Contributing to Iron Engine

Thank you for your interest in contributing to Iron Engine!

Every change from external contributors goes through a GitHub issue or a reviewed pull request against `main`. Please read the [Code of Conduct](CODE_OF_CONDUCT.md) before participating.

## Reporting Issues and Proposing Changes

- **Bug reports & feature requests:** Open a GitHub issue in `tuxpepe1893/iron-engine` with clear reproduction steps, expected vs. actual behavior, and your platform/architecture details.
- **Large changes:** Open an issue first to discuss the design before investing significant implementation time.

## Pull Request Workflow

1. Fork the repository and create a topic branch from `main`.
2. Make focused, well-tested changes. Preserve existing comments and docstrings unrelated to your change.
3. Verify your changes locally before opening a pull request:
   - **Native build & unit tests:**
     ```sh
     scons platform=<macos|linuxbsd|windows> target=editor tests=yes
     bin/<editor binary>.mono --headless --generate-mono-glue modules/mono/glue
     python3 modules/mono/build_scripts/build_assemblies.py --godot-output-dir bin
     bin/<editor binary>.mono --headless --test
     ```
   - **C# / .NET test suites:**
     Run `dotnet test` on the relevant test projects under `modules/mono/tests/` and `drivers/borealis/tests/`.
   - **Integration scripts:**
     Run the relevant Python verification scripts under `misc/iron/` (for example `test_mapping.py`, `test_mounts.py`, `test_release_notices.py`, `run_panorama_tests.py`) and `modules/mono/tests/hotreload/run_live.py` when touching those subsystems.
4. Open a pull request against `main` describing what changed, why, and which tests/checks you ran.

## Licensing

By contributing to Iron Engine, you agree that your contributions will be licensed under the [MIT License](LICENSE.txt).
