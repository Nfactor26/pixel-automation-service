# Task 4 persistence refactor and test migration

## Why Task 4 was needed

- **Version cloning spread across repositories.** Projects and prefabs each coordinated artifact copying and version publication. A failed copy could leave destination records or files behind, and a retry had no durable way to distinguish those artifacts from unrelated destination data. `VersionCloneService` now owns the workflow. It records the operation and its lease, uses stable IDs to recognize copied documents, and stages GridFS uploads before promoting them. It publishes the parent version after copying and verification succeed. An interrupted operation can resume with the same source and destination settings.
- **Membership moves used separate writes.** A move could remove the source membership before discovering a missing destination. Prefab removal also checked the control list when looking for a prefab. Screen moves and data-source group moves now check the destination and update both memberships in one MongoDB write. Screen moves return HTTP 404 when the destination cannot be matched, and prefab removal looks up prefab membership.
- **Trigger changes were split between HTTP actions, persistence, and Quartz.** Concurrent trigger edits could overwrite each other, and a failed scheduler update could leave Quartz out of sync with MongoDB. `ITriggerAdministrationService` owns validation and trigger mutations. It builds the desired list for add, edit, delete, pause, or resume, then saves it through a revision-checked replacement. Quartz reconciles from the saved templates after edits and on a recurring interval. Before dispatching a cron job, execution checks the saved definition and uses its current handler, parameters, and agent group.

## Why the tests changed

Restoring Task 4 compiled the application, but the merged test suite still used the old constructors and repository methods. After those compile errors were resolved, a reference test also exposed an assertion that counted the two old membership writes. The test now checks the source removal and destination addition inside the single scoped update.

The controller tests verify the same clone arguments, HTTP responses, and duplicate-trigger rejection through the new service contracts. The trigger integration tests still read back the saved template after add, pause, resume, and delete operations. The clone tests keep the checks for copied content, excluded build files, source preservation, duplicate rejection, and the unpublished destination after each injected failure. The fixtures supply stable document IDs and model MongoDB readback so the new batch verification can run before the original assertions.

## Validation

All 93 unit and controller cases passed without MongoDB during the test migration. The full migration run passed all 154 cases with zero skips against disposable MongoDB 9.0.4 and the loopback HTTP fixture. Production files matched the restored stash throughout that migration. [Task 4 test migration plan](../docs/TASK-4-TEST-MIGRATION.md)

The follow-up adds eight integration cases. They verify that a project clone retry reuses copied artifacts, competing clone service instances publish a destination only once, missing destinations preserve membership, and prefab moves and removal preserve control membership. They also verify that stale trigger revisions cannot overwrite a saved edit and that Quartz uses the latest MongoDB trigger definition on reconciliation after an injected scheduler failure. The combined run passed all 173 tests with zero skips. [Persistence and API test plan](../docs/PERSISTENCE-TEST-PLAN.md)
