# Task 4: MongoDB driver v3 upgrade

Date: 2026-12-04
Implementation commit: `9cf8cbe` (`Upgrade MongoDB driver to v3`)

## Changes

- Updated `MongoDB.Bson` and `MongoDB.Driver` from 2.30.0 to 3.13.0 in `Directory.Packages.props`.
- Removed the separate `MongoDB.Driver.GridFS` package reference. GridFS APIs resolve through the v3 driver package.
- No source API migrations were needed after compiling against driver v3.

## Validation

- `dotnet build Pixel.Automation.Service.sln` restored and built successfully with 0 errors and 26 warnings.
- Started the API on a temporary port with a disposable MongoDB database; Swagger returned HTTP 200.
- Uploaded a 1x1 PNG through the control image endpoint and retrieved it from GridFS; the returned bytes matched the upload.
- Stopped the temporary API process and dropped the disposable database.
- Automated tests were not run; the repository has no test project.

## Notes

- The runtime smoke check used a separate database and did not modify the project's existing database.
- The build warnings include existing package vulnerability advisories and compiler warnings; they were not addressed by this upgrade.

## Follow-up: 3.14.1 patch update

Date: 2026-12-05

- Updated `MongoDB.Bson` and `MongoDB.Driver` together from 3.13.0 to 3.14.1.
- The upstream 3.14 release notes include breaking changes. Source review found no use of the removed preview APIs or changed `ToString()` behaviors, and the project does not configure `ObjectSerializerAllowedTypesConvention`; its explicit `BsonKnownTypes` declarations remain in place.
- `dotnet build Pixel.Automation.Service.sln --verbosity minimal -p:MSBuildEnableWorkloadResolver=false -p:UseSharedCompilation=false` succeeded with 0 errors and 20 warnings.
- No MongoDB integration smoke test was run for this patch update.
