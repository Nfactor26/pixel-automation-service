# Repository coverage plan

Raise the combined NUnit unit and integration coverage to **at least 80% of executable lines and 80% of branches per repository class** on the committed persistence baseline. Apply the branch target to classes that contain branches. Measure the shared `FilesRepository` implementation separately from the project and prefab bucket adapters.

The baseline at `a7d39ba` is **37.8% line coverage** (704 of 1,862) and **29.4% branch coverage** (70 of 238) across the repository classes. The 67 unit tests and eight integration tests all passed in that measurement. Reaching 80% in each class on this baseline requires covering **802 additional lines and 126 additional branch outcomes**. The remaining work is uneven, with the largest gaps in applications, controls, references, and project-scoped writes.

Keep Task 4 in its existing stash while building this baseline. Use the regression cases in the persistence and API test plan when reapplying version cloning, membership moves, and trigger scheduling. [Persistence and API test plan](PERSISTENCE-TEST-PLAN.md)

## Running the suite

The pull request workflow runs the unit suite on Windows and the combined suite on Ubuntu with a GitHub Actions MongoDB service container. The Ubuntu job publishes the Coverlet report for review. [Run the persistence tests](../documentation/run-tests.md)

## Verified baseline

All 18 repository classes meet the applicable targets. The combined run passed 154 cases with no skips, including 93 unit and controller cases that also pass without MongoDB. Repository coverage totals 1,818 of 1,862 executable lines (97.6%) and 230 of 238 branches (96.6%). The lowest line coverage is 92.2% in `ApplicationRepository`. The lowest branch coverage is 87.5% in `TestSessionRespository`.

## Implementation waves

The remaining counts use the current per-class denominators. Remeasure after each wave.

| Wave | Repositories | Lines / branch outcomes needed | Parameterized scenarios |
| --- | --- | ---: | --- |
| 0. Make measurement repeatable | All repository classes | — | Add a repeatable Coverlet run and per-class report that combines unit tests and disposable MongoDB integration tests. Keep an infrastructure-free unit command. Validate that no selected integration test was skipped during coverage runs. |
| 1. Project-scoped documents and references | `ReferencesRepository`, `TestCaseRepository`, `TestFixtureRepository`, `TestDataRepository` | 226 / 19 | Cover create, update, delete, fixture cascades, group membership, and reference checks. Vary entity existence, project/version identity, referenced versus unused, active versus deleted, and timestamps before, equal to, and after the cutoff. Exercise single-add and bulk-copy paths with empty, one-item, and multi-item inputs where the contract supports them. |
| 2. Applications and controls | `ApplicationRepository`, `ControlRepository` | 258 / 34 | Cover application payload parsing and CRUD, screen add/rename and membership, control update/delete, and file and image reads. Vary supported and unsupported platforms, valid and malformed payloads, missing parent or screen, same target, referenced records, and multiple control versions. Use real MongoDB for embedded-array and GridFS behavior. |
| 3. Project and prefab versions | `ProjectsRepository`, `PrefabsRepository` | 119 / 37 | Cover version creation, updates, and publication order. Run shared project/prefab scenarios for source and destination versions, initial and duplicate versions, and active versus published version updates. Add project-only cases for fixture, test, and data-source bulk copies. Inject a failure at each distinct artifact-copy step and check which parent version is visible. |
| 4. File stores | `FilesRepository`, `ProjectFilesRepository`, `PrefabFilesRepository`, `ComposeFilesRepository` | 62 / 11 | Run the shared file cases for both project and prefab buckets. Cover known and missing names, version isolation, empty/single/multiple tag filters, matching and nonmatching extensions, replacement and delete readback, and compose enumeration. Assert bytes and metadata through GridFS. |
| 5. Execution and statistics | `TestSessionRespository`, `TestResultsRepository`, `ProjectStatisticsRepository`, `TestStatisticsRepository` | 58 / 20 | Vary paging filters and sort direction, missing and existing identities, processed and unprocessed states, result projections, and trace scoping. Cover first and existing monthly records, different project versions, leap-year month boundaries, mixed results, and all-failure versus successful timing samples. |
| 6. Templates and handlers | `TemplateRepository`, `TemplateHandlerRepository` | 79 / 5 | Cover create/update/delete, id/name queries, duplicate names, and trigger state changes. Vary missing and existing records, empty/single/multiple trigger lists, pause versus resume, and empty, filtered, and final pages. Keep revision-conflict and reconciliation regression cases with the Task 4 slice that introduces them. |

## Parameterized test conventions

- Use NUnit `[TestCase]` for inputs that vary one or two values, such as timestamp position, delete state, or sort direction.
- Use `[TestCaseSource]` with named cases for structured inputs, entity types, or fault-injection steps. Share cases across project and prefab flows where their contracts match.
- Select combinations that exercise different branches. For example, vary project and version independently to detect either filter being dropped. Keep assertions specific to each case, including the returned data or error and the database effect that matters.
- Use NSubstitute to drive missing results, different cursor batches, and write or collaborator failures. Assert rendered filters and updates in unit tests. Verify resulting persisted state in integration tests.

## Challenges and safeguards

- **Version cloning is the hardest area to isolate.** It spans MongoDB documents and GridFS uploads, with publication at the end. Use fault injection for failure ordering and disposable MongoDB for persistence and readback. For known Task 4 defects, add regression tests with the matching fix so the baseline suite can stay green.
- **GridFS and embedded MongoDB updates need server verification.** Collection substitutes can check that a query or update was sent. A real server is needed to check positional array updates, metadata, and upload/delete behavior. Use a fixed MongoDB image version for CI, isolated databases, and deterministic seeded records.
- **Coverage can reward shallow assertions.** The two bucket adapters started at 100% line coverage because they contain 12 executable lines each. Review coverage and assertions for the workflows being refactored.
- **Some paths may be unreachable through the public API.** Confirm callers before writing a test for an apparently unused method, such as the private `ControlRepository.FindControlByIdAsync`. Record the gap and decide whether to remove dead code as a separately reviewed change.

- **Prefab membership needs a regression case with Task 4.** The baseline prefab removal looks up control membership before pulling a prefab from its screen. Exercise removal and moves of an already assigned prefab with distinct control and prefab IDs alongside the Task 4 fix.
- **Driver upgrades and refactors can change the coverage denominator.** Aggregate compiler-generated async code under the repository that owns it and keep the same report rules between runs. Investigate unexpected count changes before comparing percentages.

## Completion checks

1. The unit suite runs without external infrastructure. The combined run uses disposable MongoDB and publishes test results and Cobertura coverage.
2. The verified baseline reached the planning target of 80% line and applicable branch coverage per repository class.
3. Review the decisions that matter for refactoring, including version visibility after a copy failure, scoped writes and deletes, and the treatment of deleted records in change feeds.
