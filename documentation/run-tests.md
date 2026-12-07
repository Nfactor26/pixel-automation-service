# Run the persistence tests

Run the commands below from the repository root with the .NET 10 SDK installed. The test project uses NUnit and NSubstitute.

| Suite | What it exercises | What it needs |
| --- | --- | --- |
| Unit and controller | Repository filters, updates, and collaborator calls. Controller responses, request forwarding, and file handling through direct action calls. | .NET SDK |
| MongoDB integration | Persisted CRUD, paging and change feeds, embedded arrays, version cloning, statistics, and GridFS files. | A disposable MongoDB server |
| HTTP integration | ASP.NET Core multipart binding for the control image upload. A loopback host receives the request and a substitute repository records the bound metadata and bytes. | .NET SDK and an available loopback port |

## Run unit and controller tests

These tests substitute MongoDB collections, repository interfaces, and service collaborators as needed. The command runs without a database or a separately hosted API.

```powershell
dotnet test tests/Pixel.Persistence.Tests/Pixel.Persistence.Tests.csproj --filter 'TestCategory!=Integration'
```

Use the fully qualified test name to run a fixture or method. A filter on a parameterized method selects all its cases.

```powershell
dotnet test tests/Pixel.Persistence.Tests/Pixel.Persistence.Tests.csproj --filter 'FullyQualifiedName~TestSessionControllerMapsDeleteOutcome'
dotnet test tests/Pixel.Persistence.Tests/Pixel.Persistence.Tests.csproj --list-tests
```

In the test source, `[Test(Description = "...")]` describes a standalone case. Each `[TestCase(..., Description = "...")]` describes the expected behavior for that input, including cases where the parameters are booleans, flags, or counts.

## Run integration tests only

Use the URI of a running disposable MongoDB instance. The MongoDB fixtures create uniquely named test databases and drop them during teardown. The HTTP test starts its own loopback host.

```powershell
$previousMongoUri = $env:PIXEL_TEST_MONGODB_URI
$previousHttp = $env:PIXEL_TEST_HTTP
try {
    $env:PIXEL_TEST_MONGODB_URI = 'mongodb://127.0.0.1:27017'
    $env:PIXEL_TEST_HTTP = '1'
    dotnet test tests/Pixel.Persistence.Tests/Pixel.Persistence.Tests.csproj --filter 'TestCategory=Integration'
}
finally {
    $env:PIXEL_TEST_MONGODB_URI = $previousMongoUri
    $env:PIXEL_TEST_HTTP = $previousHttp
}
```

Replace the example URI if your MongoDB instance uses a different port or connection string. The MongoDB fixtures skip when the URI is unset. The multipart test skips unless `PIXEL_TEST_HTTP=1`.

## Run the full suite with coverage

Set both integration environment variables as shown above, then run the full suite with Coverlet.

```sh
dotnet test tests/Pixel.Persistence.Tests/Pixel.Persistence.Tests.csproj --settings tests/RepositoryCoverage.runsettings --collect "XPlat Code Coverage" --logger "trx;LogFileName=tests.trx" --results-directory .builds/repository-coverage
```

The pull request workflow runs the unit suite on Windows. The Ubuntu job runs the full suite against a GitHub Actions MongoDB service container and enables the loopback HTTP integration test. A failing test fails the job. Coverage is published for review.

The output directory contains `tests.trx` for test outcomes and a subdirectory with `coverage.cobertura.xml` for repository coverage. GitHub Actions uploads both as the `repository-coverage` artifact, including reports produced by failing runs.

To update the CI version of MongoDB, edit the service image tag. [Workflow](../.github/workflows/build-and-unit-test.yml)

[Persistence test change record](../change-records/persistence-test-suite.md)
