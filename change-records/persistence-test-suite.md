# Persistence test suite and repository coverage

**Date** 2026-12-07

## Changes

- Added `Pixel.Persistence.Tests` to the solution using NUnit and NSubstitute. Unit tests exercise repository query and update definitions, scope checks, and collaborator calls. Controller tests call actions directly and check response codes, arguments, paging, uploads, archives, triggers, and authentication results.
- Added opt-in integration tests with disposable MongoDB databases. They verify query and update behavior against the server, including project and version scoping, change feeds, embedded membership, GridFS, execution statistics, and version visibility when a copy step fails.
- Added a loopback HTTP integration test for multipart control-image uploads. It verifies that ASP.NET Core binds the named metadata field and file content and passes them to the repository.
- Added a description to each of the 154 NUnit cases across 110 test methods, including a separate description for each parameterized input. The descriptions identify the expected behavior and, where relevant, the expected side effect or error.
- Configured the pull request workflow to run unit tests on Windows and the combined suite on Ubuntu, where GitHub Actions manages the disposable MongoDB service container. The Ubuntu job runs `dotnet test` with Coverlet and publishes the test results and coverage report. Test failures fail the job.
- Documented prerequisites, suite filters, opt-in environment variables, and coverage outputs. [Run the persistence tests](../documentation/run-tests.md)

## Validation

- The unit and controller suite passed 93 cases without MongoDB. The combined suite passed 154 cases, including 61 integration cases, with zero skips.
- In the local baseline run, all 18 repository classes, including the shared file repository, exceeded 80% coverage for lines and applicable branches. Aggregate repository coverage was 97.6% of executable lines and 96.6% of branches.

## Refactoring follow-up

The baseline suite was established while Task 4 was stashed. The Task 4 change record describes the restored refactor and the subsequent test migration. [Repository coverage plan](../docs/REPOSITORY-COVERAGE-PLAN.md) · [Task 4 change record](task-4-persistence-refactor.md)
