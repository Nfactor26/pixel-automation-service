# Task 2: .NET 10 migration

Date: 2026-12-04
Implementation commit: `0dc8b2e` (`Migrate solution to .NET 10`)

## Changes

- Moved the shared target framework to `Directory.Build.props` and set it to `net10.0` for all four projects.
- Centralized package versions in `Directory.Packages.props` and removed per-project version attributes.
- Updated the Microsoft and ASP.NET Core package references to the .NET 10 line; updated Web CodeGeneration Design to 10.0.3.
- Updated the API container SDK and runtime images to .NET 10 Alpine images.
- Updated the CI SDK matrix from .NET 8 to .NET 10.

## Validation

- `dotnet msbuild <project> -getProperty:TargetFramework` resolved to `net10.0` for all four projects.
- `dotnet build Pixel.Automation.Service.sln --no-restore` succeeded with 0 errors and 18 warnings.
- Tests were not run.

## Notes

- The build warnings include existing package vulnerability advisories and compiler warnings; they were not addressed by this migration.
