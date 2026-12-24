# Retrace.RegressionSample

A test add-in for [regression tests in code](../../docs/regression-tests.md): commands with the message box habits that make a user interface hard to test, and the tests for them.
It is not part of the release bundle. `NETLOAD` it with Retrace installed, or on a VM install it with `tools/vm/install-samples.sh`.

Build: `dotnet build -c Release` (AutoCAD 2026, net8.0-windows). The folder `recordings` must stay beside the dll.

- `BadUi.cs`: the commands, one ribbon button each (tab "Bad UI").
- `Tests.cs`: the tests, two ribbon buttons, and the commands `RSTEST` (every test must PASS) and `RSTESTBAD` (every test must FAIL or be NOT-RUN).
