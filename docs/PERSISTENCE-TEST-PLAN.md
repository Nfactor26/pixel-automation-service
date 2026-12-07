# Persistence and API test plan

Build the first repeatable test suite on the committed baseline at `a7d39ba`. The Task 4 work is preserved in Git stash `73b0eb48f7253a6679c763dbefa40449f0674d36`. Keep it separate while establishing current behavior, then reapply it in reviewable slices.

Use **NUnit** and **NSubstitute**. Repository coverage comes first. Controller coverage includes every concrete controller. Portal UI tests are optional.

## Test structure

- Add a .NET test project under `tests/` to the solution. Put NUnit, the NUnit adapter, NSubstitute, and Microsoft.NET.Test.Sdk versions in `Directory.Packages.props` using the existing central package management.
- Exercise real repository implementations through their public interfaces. Substitute MongoDB collection, cursor, and collaborator interfaces where useful. Render MongoDB definitions with the driver serializer to check what the repository sends for scope, projections, sort, and updates.
- Invoke real controller actions with substituted dependencies. Verify the relevant action result, payload, and forwarded inputs. Use real HTTP only for contracts that require MVC binding, filters, headers, or serialization.
- Keep the unit suite independent of Docker, MongoDB, and credentials. Run server-dependent checks against a disposable database in a separate suite or an explicit integration category. Use isolated data and avoid the developer database.
- For each concrete type, cover at least one representative success and one meaningful alternate outcome or semantic boundary. Add cases for different behaviors within a type. Prefer assertions on outcomes and database commands over counts of internal method calls.

## Implementation tasks

| Task | Coverage | Acceptance |
| --- | --- | --- |
| 1. Set up the test project | Solution discovery, central package versions, test naming, and shared MongoDB cursor and command-capture fixtures where needed | A solution-level `dotnet test` discovers and runs NUnit tests without infrastructure. |
| 2. Project-scoped repositories | `ProjectsRepository`, `PrefabsRepository`, `ReferencesRepository`, `TestFixtureRepository`, `TestCaseRepository`, `TestDataRepository` | Cover duplicate creation and version lookup, project/version isolation, strict `laterThan` behavior, soft-delete visibility, membership updates, fixture cascades, and data-source usage checks. |
| 3. Application and artifact repositories | `ApplicationRepository`, `ControlRepository`, `ProjectFilesRepository`, `PrefabFilesRepository`, `ComposeFilesRepository` | Cover application and control identity, screen membership, in-use delete checks, incremental reads, missing files, and the bucket or metadata distinctions between each store. Exercise GridFS details that require the real driver against disposable MongoDB. |
| 4. Execution and statistics repositories | `TestSessionRespository`, `TestResultsRepository`, `ProjectStatisticsRepository`, `TestStatisticsRepository` | Cover session and result filters, paging and projection, processed-state writes, result or trace identity, and how project and per-test aggregates count outcomes for a version and month. |
| 5. Scheduling repositories and repository audit | `TemplateRepository`, `TemplateHandlerRepository`, and shared collection helpers exercised through callers | Cover name filters, filtered totals across pages, and representative template trigger and handler writes. Check that every concrete repository in Tasks 2–5 has coverage. |
| 6. Controller unit tests | `ApplicationController`, `ControlController`, `ProjectsController`, `PrefabsController`, `ReferencesController`, `FixturesController`, `TestsController`, `TestDataController`, `ProjectFilesController`, `PrefabFilesController`, `ComposeFilesController`, `TestSessionController`, `TestResultController`, `ProjectStatisticsController`, `TestStatisticsController`, `TemplatesController`, `HandlersController`, `TriggersController`, and `AuthenticationController` | Cover success and relevant alternate outcomes across all controller families, with particular attention to conflicts, missing resources, pagination, file results, and authentication schemes. |
| 7. Add focused integration coverage | MongoDB query and update behavior, GridFS round trips, and HTTP contracts that action tests cannot exercise | Verify representative pagination with real matching records, cross-version isolation and deleted-record visibility, file bytes and metadata readback, and multipart upload binding. Keep integration tests selectable separately from the default unit run. |
| 8. Reapply Task 4 in slices | Version cloning, membership moves, and trigger administration with Quartz | For each slice, add tests that fail on the committed baseline for the intended fix and pass with the slice applied. Cover interrupted clone retry and publication, missing destination preserving membership, revision conflicts, and scheduler reconciliation after an injected failure. |

## Baseline and regression rules

Pin behavior that callers depend on. Record known defects as follow-up scenarios until the corresponding fix is reapplied. The baseline suite should pass against the committed code, and the normal unit command should remain repeatable with no external services. Run the suite after each task and capture the results and remaining gaps in the implementation handoff.

## Running the tests

```powershell
dotnet test Pixel.Automation.Service.sln --filter 'TestCategory!=Integration'
```

To run the integration category, set `PIXEL_TEST_MONGODB_URI` to a disposable MongoDB instance and set `PIXEL_TEST_HTTP=1` to allow the HTTP binding test to open a loopback listener. MongoDB tests create and drop a unique database for each run. Tests that lack their opt-in setting are skipped.

```powershell
dotnet test Pixel.Automation.Service.sln --filter 'TestCategory=Integration'
```

## Baseline status

Tasks 1–7 provide 67 unit cases and eight integration cases. The unit suite exercises all 19 concrete controllers and the repository logic that can be isolated through collection and collaborator interfaces. The integration suite covers the concrete GridFS repositories, real MongoDB query behavior and statistics, and multipart HTTP binding. Together they exercise all 17 concrete repository implementations. Complete the [80% repository coverage plan](REPOSITORY-COVERAGE-PLAN.md) before reapplying the stashed refactor in Task 8.
