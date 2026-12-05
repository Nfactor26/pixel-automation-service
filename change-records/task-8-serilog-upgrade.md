# Task 8: Serilog package upgrades

Date: 2026-12-05

## Changes

- Updated `Serilog.AspNetCore` from 8.0.3 to 10.0.0 to align with the application's .NET 10 target.
- Updated `Serilog.Sinks.File` from 5.0.0 to 8.0.0, `Serilog.Sinks.Http` from 8.0.0 to 9.2.1, and `Serilog.Sinks.OpenTelemetry` from 1.2.0 to 4.3.0.
- Kept `Serilog.Enrichers.Span` at 3.1.0; it is already the latest stable version found.
- Added `Serilog.Sinks.PeriodicBatching` as an explicit runtime dependency after a clean launch reproduced a missing `Version=3.0.0.0` assembly error from Serilog configuration assembly discovery. The current pin is 5.0.0, the latest stable package found; it carries assembly version 5.0.0.0.
- No logging configuration or application API changes were intended.

## Validation

- A clean solution rebuild with the final package versions succeeded with 0 errors and 20 warnings.
- Launched the rebuilt API in Development; it started on `https://localhost:5001` and `http://localhost:5000` without the missing-assembly error. Swagger returned HTTP 200.
- Stopped the validation service after the smoke check.
- No automated tests were run.

## Notes

- `Serilog.AspNetCore` follows the ASP.NET Core major versioning and package 10.0.0 supports the project's .NET 10 target.
- Three pre-existing staged Portal files were intentionally excluded from this task.
