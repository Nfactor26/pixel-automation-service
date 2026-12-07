# Task 4 test migration

1. Update repository and controller fixtures for the restored constructor signatures. Verify that version actions still forward the same project or prefab ID and both versions, and that deleted prefabs still block cloning.
2. Exercise trigger administration through its new service. Preserve duplicate rejection, scheduler isolation on rejection, persisted trigger membership, pause and resume behavior, and unrelated template settings. Assert the equivalent ID and trigger list on the replacement write.
3. Run the existing clone integration scenarios against `VersionCloneService`. Keep the assertions about copied content, excluded files, source preservation, duplicate rejection, and absence of a published version after each injected copy failure.
4. Run the unit and integration suites and review the test diff against the merged baseline. Record any behavioral difference the restored code exposes while keeping the original expectation.

## Validation

All 93 unit and controller cases passed without MongoDB. All 154 cases passed with disposable MongoDB 9.0.4 and the loopback HTTP fixture enabled.

The membership-write test now checks the source removal and destination addition in the single update issued by the restored repository. Clone failure tests still verify that the injected exception reaches the caller and the destination version stays unpublished.
