# Task 5: Quartz 4 upgrade

Date: 2026-12-04
Implementation commit: `75b742e` (`Upgrade Quartz to v4`)

## Changes

- Updated Quartz from 3.22.5 to 4.9.2.
- Removed the separate dependency-injection and hosting packages, which are merged into `Quartz` in v4.
- Removed `Quartz.AspNetCore`; this service does not use its HTTP API or dashboard.
- Migrated job execution to `ValueTask` with a cancellation token, updated `JobDataMap` and trigger fire-time access, and changed scheduler calls to v4 options and token signatures.
- Passed job cancellation through to agent dispatch, ensuring a canceled semaphore wait does not release a semaphore it never acquired.
- Kept the in-memory job store; Quartz's ADO.NET schema migration does not apply.

## Validation

- `dotnet build Pixel.Automation.Service.sln --no-restore --verbosity quiet -p:OutputPath=<isolated Task5Validation folder>` succeeded with 0 errors and 8 warnings.
- Started the API from the isolated output with a separate MongoDB database; Swagger returned HTTP 200.
- Stopped the temporary process and dropped the disposable database.
- Automated tests were not run; the repository has no test project. Scheduled job execution was not exercised.

## Notes

- The standard output directory was locked by an already-running `pixel-persistence` process, so the build used a task-specific output folder and left that process untouched.
- The build warnings include existing package vulnerability advisories and compiler warnings; they were not addressed by this upgrade.
