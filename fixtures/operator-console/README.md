# fixtures/operator-console/

Synthetic example bodies of the operator routes the console reads (`GET /internal/operator/session`, `GET /internal/operator/settings/{group}`, `GET /internal/operator/settings/{group}/history`). The routes are not in `contracts/openapi.yaml`, so these files are the shared description of their member names:

- `tests/Identity.IntegrationTests/Operators/Http/OperatorConsoleWireNameTests.cs` compares the member-name structure of the real responses with them (a renamed, added or removed member fails);
- `apps/web/projects/console/src/app/api/operator-wire.spec.ts` parses them with the console's readers (a member a reader needs and the file lacks fails).

A `null` value stands for "null or any value" in the .NET comparison; every member must still be present. All values are made up. The settings files show the `test.settings` group the test host declares (two fields and one secret slot), not a production group.
