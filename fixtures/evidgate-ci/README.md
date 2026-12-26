# fixtures/evidgate-ci

Test sources whose real output is the recorded input of the `junit-pytest/ci-*` golden cases.

## Refresh

```bash
fixtures/evidgate-ci/refresh.sh
```

Needs `uv` and the .NET SDK. The script runs the pytest files here and one xUnit class of this
repository, then rewrites every `junit-pytest/ci-*/report.xml`. Machine paths, host name and timings
are replaced, so an unchanged tree gives byte-identical files. `--xunit-report <file>` reuses an
xUnit JUnit report produced on another machine.

`expected.json` is never generated: it states what the mapping documents in `contracts/adapter/` say
the mapper must produce. A difference after a refresh is a change in a producer or a mapper bug.

The `playwright-reporter/ci-*` cases need no refresh: they keep the Playwright project itself and run
it live.
