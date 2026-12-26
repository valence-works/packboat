# 0024 · The status says how an application is doing now

26 December 2026. Owner approved the design. It covers applications in [Azure](0021-azure-rollout.md). Applications on local Docker keep the checks they had.

## Decision

The worker checks every application in Azure once a minute, and right after each deployment. The lists and environment cards show the result. "Deployed" is gone, because it only said that the last deployment had worked.

| Status | When |
| --- | --- |
| **Ready** | Every copy is ready and the public address answers. |
| **Degraded** | Some copies aren't ready, Azure restarted one in the last 15 minutes, Azure sends visitors to another version, or one check failed. |
| **Down** | Two checks in a row, at most three minutes apart, found no ready copy, or a public address that is closed, gives no answer or gives a server error. |
| **Checking** | There was no check since the last deployment. |
| **Unknown** | The last check is more than three minutes old, for example because the worker stopped or Azure doesn't answer. An old answer is never shown as the current one. |

An application gets the worst status of its services, because Packboat can't know which service matters less. The page names the service, the reason that Azure gives and since when.

A change that runs is shown first, then Degraded or Down, then a change that failed.

- **The worker does the checks,** because a hosted portal may not read Container Apps.
- **The worker looks at every copy, not at Azure's own health value.** Azure calls a service healthy that hangs, fails its readiness check or answers every request with an error, and calls one unhealthy whose other copy still serves everybody.
- **The public address is visited like a visitor would,** at `/`, without following redirects. The worker also reads whether the address is open and which version gets its visitors. Any answer below 500 counts, because a page that isn't found or needs a sign-in also shows that the program works.
- **A check never changes anything.** Packboat doesn't restart, roll back or repair by itself.
- **Several workers share the work.** A check starts with a claim in the database, so two workers never count one failure twice. One application that is slow or can't be read doesn't hold up the others.
- **One row per application.** It holds the last check and disappears with the application. There are no measurements to keep.

## Consequences

- A service that stops shows as Degraded within about a minute, and as Down a minute later.
- Azure doesn't say why a program stopped. Running out of memory looks the same as any other crash. The last lines of the log would tell, and are the first thing to add later.
- A check costs two reads per service, and one more and a visit for the public one. Azure allows 25 reads a second for each login.
- After a gap of more than three minutes the worker starts afresh, so it forgets earlier restarts and doesn't see those from during the gap.
- A service without a public address and without its own readiness check counts as ready when its port is open.
- While somebody's own copy of Packboat is off, nobody checks. The page says Unknown when it is on again, until the first check.

## Evidence

On 26 December 2026 services in a temporary environment in a real subscription were broken on purpose, while a visitor kept requesting each of them.

| What broke | What Azure said about the revision | What visitors got | What the worker looks at |
| --- | --- | --- | --- |
| One crash, or out of memory | Unhealthy for about 35 seconds | Errors for about 35 seconds | The restart count, which went up |
| Crashes at every start | Unhealthy | Errors and time-outs | The copy isn't ready |
| Crashes 20 seconds after every start | Unhealthy, once shortly Healthy | Errors and time-outs | The copy isn't ready, the restart count goes up |
| Fails its readiness check | Healthy | Time-outs | The copy isn't ready |
| Hangs | Healthy, and never restarted in 13 minutes | Time-outs | The copy isn't ready |
| Answers everything with HTTP 500 | Healthy | HTTP 500 | The public address |
| One of two copies isn't ready | Healthy | Nothing wrong | That copy isn't ready |
| One of two copies keeps crashing | Unhealthy | Nothing wrong | That copy isn't ready |
| Somebody stopped it in Azure | Healthy | HTTP 404 | The revision isn't active |

The copies showed a crash within 10 seconds, and a hanging program after about 40. The simulation in the tests uses the same answers.

`ApplicationHealthTests.cs` covers the rules, `ApplicationHealthServiceTests.cs` the timing, several workers and an Azure that doesn't answer, and `AzureApplicationCheckTests.cs` what the worker reads from Container Apps. `--azure-environment` breaks and repairs a service and follows it in the browser.

Not run yet: the worker's own check in a real subscription. `AzureApplicationProof` includes it for the next time.
