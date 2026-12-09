# Admin Dashboard API

For measured query costs and their scope, see [Engineering Evidence](ENGINEERING_EVIDENCE.md#sql-and-resources). This service's nine fixed SELECT queries exclude the account-validation query: the controlled authenticated HTTP workload measured ten commands per dashboard request. These are different measurement boundaries, not an additional per-student query loop.

`GET /api/admin/dashboard` requires a valid Bearer JWT with the existing `Admin` role.
It accepts no body or query parameters. Responses use camelCase and `Cache-Control: no-store`.

## Success: HTTP 200

Illustrative values; stage IDs are read from the server catalog, not derived from their order:

```json
{
  "totalStudents": 5,
  "notStartedStudents": 1,
  "studentsCompletedAtLeastOneStage": 3,
  "stageDistribution": [
    { "stageId": 1, "stageName": "المقدمة والتعليمات", "studentCount": 2 },
    { "stageId": 2, "stageName": "المتغيرات", "studentCount": 1 },
    { "stageId": 3, "stageName": "الشروط", "studentCount": 1 },
    { "stageId": 4, "stageName": "الحلقات التكرارية", "studentCount": 0 },
    { "stageId": 5, "stageName": "المصفوفات", "studentCount": 1 }
  ]
}
```

- `totalStudents`: non-deactivated accounts assigned `User`, using the same eligibility filter as Admin Student Management. Accounts with `Admin` are excluded even if they also have `User`. Email confirmation is not required to be counted as a registered student.
- `notStartedStudents`: eligible students with no persisted learning-activity completion. Login dates and XP are not used to infer completion.
- `studentsCompletedAtLeastOneStage`: eligible students who completed every activity in at least one stage. Students are counted once, regardless of how many stages they completed.
- `stageDistribution`: all five catalog stages, ordered by stage order. Each student belongs to the first incomplete stage after completing earlier stages; a new student belongs to Stage 1 and a student who completed all stages stays in Stage 5. This follows sequential learning progression. Counts sum to `totalStudents`.

The response contains aggregate counts only. Student IDs and personal information are not returned. Stage names are display labels keyed by catalog order because the Stage entity does not store titles.

## Errors and frontend behavior

- `401`: missing, invalid, expired, deactivated-account, or invalidated JWT. Use the existing authentication/refresh workflow.
- `403`: authenticated caller without the `Admin` role. Hide the Admin UI, and do not retry with the same credentials.
- `500`: unexpected server/database error or invalid learning catalog, handled by the existing global exception middleware. Show an error and allow retry; do not display failed statistics as zero.

Show a loading state while fetching. A successful zero-student response contains zero totals and five zero-count buckets. Refresh after student creation, deactivation/reactivation, or a manual Dashboard refresh. Treat each response as one aggregate snapshot.

## Implementation and verification

The PL controller handles authorization and response mapping. BLL uses the existing DbContext access pattern and shared Admin student eligibility query; DTOs remain in DAL. Nine fixed SELECT queries (catalog, three totals, five bucket counts) perform server-side counts with EXISTS predicates. No per-student service calls or activity histories are loaded. A serializable read transaction keeps these queries consistent; SQL Server may briefly block concurrent account/progress writes while the read completes.

No additional migration is required. The pending `20261119120000_AddAdminStudentManagement` migration is still required before running the Admin backend against an existing database. No migration is applied by this endpoint.

The isolated Admin offline harness includes authorization, zero students, partial/full stage completion, all stages complete, excluded accounts, catalog IDs, names, and bucket-total assertions. Run after a successful Release build:

```powershell
dotnet run --project .\tests\CodyPlus.Authentication.Checks\CodyPlus.Authentication.Checks.csproj -c Release --no-build -- --offline-admin-student-checks
```

The recorded local Admin and SQL workload checks passed; see [Engineering Evidence](ENGINEERING_EVIDENCE.md). The owner also confirmed an authorized production dashboard smoke test. These scoped results do not establish unrestricted production capacity.
