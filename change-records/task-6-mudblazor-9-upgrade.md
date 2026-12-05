# Task 6: MudBlazor 9 upgrade

Date: 2026-12-05
Implementation commit: `f93f665` (`Upgrade MudBlazor to v9`)

## Changes

- Updated MudBlazor from 6.12.0 to 9.14.0.
- Migrated dialog APIs, including the dialog instance type and asynchronous dialog service methods.
- Updated table and autocomplete server-data callbacks for cancellation-token signatures.
- Migrated file upload content and activation to the v9 `CustomContent` API.
- Added the required popover provider and migrated removed toolbar/dialog parameters.
- Removed the unused Open Iconic stylesheet import that referenced a missing file.

## Validation

- Cleaned and rebuilt `Pixel.Automation.Service.sln` into the normal Visual Studio outputs; build succeeded with 0 errors.
- Ran the built service locally and verified HTTP 200 for the app page, current Portal WebAssembly assembly, MudBlazor WebAssembly assembly, and MudBlazor CSS.
- The clean build replaced stale WebAssembly artifacts that had been inconsistent with the v9 compiled Portal.
- Automated tests and an interactive browser check were not run.

## Notes

- The build reported existing package advisory and compiler warnings; they were not part of this upgrade.
- Three previously staged Portal files were intentionally excluded from the implementation commit.
