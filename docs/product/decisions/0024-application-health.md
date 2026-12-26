# 0024 · The status says how an application is doing now

26 December 2026. Owner approved the design. It covers applications in [Azure](0021-azure-rollout.md). Applications on local Docker keep the checks they had.

## Decision

The worker checks every application in Azure once a minute, and right after each deployment. The lists, the environment cards and **Operate** show the result. "Deployed" is gone, because it only said that the last deployment had worked.

| Status | When |
| --- | --- |
| **Ready** | Every copy is ready, the public address answers and the database server runs. |
| **Degraded** | Some copies aren't ready, Azure restarted one in the last 15 minutes, at least 5% of 20 or more requests failed in 5 minutes, Azure sends visitors to another version, or one check failed. |
| **Down** | Two checks in a row, at most three minutes apart, found no ready copy, a public address that is closed, gives no answer or gives a server error, or a database server that doesn't run. |
| **Checking** | There was no check since the last deployment. |
| **Unknown** | The last check is more than three minutes old, for example because the worker stopped or Azure doesn't answer. An old answer is never shown as the current one. |

An application gets the worst status of its services, because Packboat can't know which service matters less. The page names the service, the reason that Azure gives and since when.

A change that runs is shown first, then Degraded or Down, then a change that failed.

- **The worker does the checks,** because a hosted portal may not read Container Apps.
- **The worker looks at every copy, not at Azure's own health value.** Azure calls a service healthy that hangs, fails its readiness check or answers every request with an error, and calls one unhealthy whose other copy still serves everybody.
- **The public address is visited like a visitor would,** at `/`, without following redirects. The worker also reads whether the address is open and which version gets its visitors. Any answer below 500 counts, because a page that isn't found or needs a sign-in also shows that the program works.
- **Failed requests are counted for this version only,** by Azure, for the public service and for every other service that speaks HTTP. This also shows a page that fails while `/` works, and an internal service that only returns errors. Only server errors count. The numbers run three to four minutes behind. When Azure Monitor doesn't answer, the rest of the check still counts and the panel says that this number is missing. A service that was failing stays Degraded for 15 minutes then, because no number is no sign of a repair.
- **The database server is one for all applications in an environment.** The worker reads whether Azure runs it, only for an application that uses it. It doesn't use Azure's "database is alive" measurement, because people report that it says 0 for servers that work. A server that Azure is changing counts as running, because most changes don't stop it.
- **A check never changes anything.** Packboat doesn't restart, roll back or repair by itself.
- **Several workers share the work.** A check starts with a claim in the database, so two workers never count one failure twice. One application that is slow or can't be read doesn't hold up the others.
- **One row per application** holds the last check. A second table keeps for 30 days when each service was fine and when it had a problem. There are no measurements to keep. Both disappear with the application.

### On the canvas

**Operate** draws an application in Azure as it was designed, with the state of each service on its block. It replaces the separate page with applications in Azure.

- **Smoke is Degraded and fire is Down.** They stay with the service that has the problem. A connection to a service that is down turns red.
- **The panel says what is wrong, since when, and how long after which version.** It says "after v5", never "because of v5", because Packboat can't know that. It calls the version before it good only when the checks saw it and found nothing.
- **Trouble that changes between smoke and fire is one problem,** also when a repair failed in between. After more than an hour without checks it counts as a new one, and the panel says when it was found instead of since when.
- **Roll back is the main button when the trouble began within an hour after a deployment,** and the version before didn't have it. It never is while the database server has trouble, or for trouble that began then, because every version uses the same server. Later, or after a rollback, it is an ordinary button. A person decides, because a rollback doesn't undo changes to the database.
- **People who may not deploy see the same canvas,** without the names of settings.
- **A gap in the checks is a gap in the history.** Packboat never fills in what it didn't see, and the panel says how long nobody checked. Only a gap of up to an hour in the middle of one problem counts as part of that problem.

### The e-mail

Somebody who may deploy can switch on an e-mail for an application with a public address, on its panel in **Operate**. It is off until then, because Azure charges about $4.40 a month for it.

- **Azure tests the address and sends the e-mail,** so it also works while Packboat is off. Packboat only makes the test and the rule.
- **Azure opens the address from Amsterdam, Dublin and Virginia every 15 minutes.** The e-mail goes out when two of the three fail, and another one when the address works again. Microsoft recommends five places or more, which costs more. More often costs more: every 5 minutes is about three times the price.
- **Azure sends nothing to a new address until somebody confirms it.** It sends a code, which works for 30 minutes, and counts a confirmed address for everything in the same Microsoft tenant. The panel says when Azure still waits, and can ask for a new code. Only a preview of Azure's API tells this. If Azure doesn't answer, the panel says so and the rule still works. **Resend** on the action group in the Azure portal also sends a new code.
- **The test expects the status that the site answered when this version was deployed,** because Azure accepts only one. When the site fails or is too busy at that moment, it expects what it did before, or else 200. If the site then normally answers something else, switch the e-mail off and on once it works.
- **A deployment only changes the test.** The rule stays the same, so an alert that is active during a rollback still ends with the second e-mail.
- **The worker keeps the rule the same as the choice.** It follows every deployment, and removes everything with the application. Somebody who deploys it again chooses again. While an application has no public address, the choice stays and there is no rule. When Azure refuses, the panel says why and the worker tries again every minute.
- **One address for each application.** A mailing list reaches more people, but one member who uses the unsubscribe link in Azure's e-mail stops it for the whole list. Packboat doesn't see that. Only somebody who may deploy sees the address.

## Consequences

- A service that stops shows as Degraded within about a minute, and as Down a minute later.
- Azure doesn't say why a program stopped. Running out of memory looks the same as any other crash. The last lines of the log would tell, and are the first thing to add later.
- A check costs two reads per service, one more for a service that speaks HTTP, one more and a visit for the public one, and one for the database server. Azure allows 25 reads a second for each login.
- After a gap of more than three minutes the worker starts afresh, so it forgets earlier restarts and doesn't see those from during the gap.
- A worker does at most 8 checks at the same time for each cloud connection, and starts new ones every 5 seconds. With one worker and more than about 90 applications on one connection, a check comes less than once a minute.
- A database server that runs but refuses a login or is full doesn't show by itself. The service that uses it does, when it fails.
- A service that was repaired can stay Degraded for about 8 minutes, until the failed requests are out of the count. One with about 20 requests in 5 minutes can go back and forth between Ready and Degraded.
- A service that speaks something else than HTTP has no failed requests to count.
- Azure charges for measurements that are read above a million a month. That is about 23 services that speak HTTP, checked every minute.
- A service without a public address and without its own readiness check counts as ready when its port is open.
- While somebody's own copy of Packboat is off, nobody checks. The page says Unknown when it is on again, until the first check. The e-mail still works.
- The e-mail only knows whether the public address answers. A service inside that fails, or a page that fails while `/` works, sends nothing.
- A deployment that changes what `/` answers, such as from a page to a sign-in, can cause an e-mail in the seconds before the test follows. A site that changes it without a deployment keeps failing the test until somebody deploys, or switches the e-mail off and on.
- Each environment gets one Application Insights resource for the results. It stays when the last e-mail is switched off, and somebody deletes it together with the environment in the Azure portal. Azure adds its own rule "Failure Anomalies" to it, with the receiver "Application Insights Smart Detection" of the subscription, which can be in another resource group. That rule looks at requests and dependencies, and the applications don't send any, so it has nothing to report. Azure keeps the rule when the resource goes, so delete both.
- After a restore from a backup, `packboat` lists the tests and action groups in Azure that the backup doesn't know, because they can still cost money, send e-mails and hold an address.

## Evidence

![Operate with a service that is down shortly after a deployment](../../reviews/service-health/operate.png)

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

`ApplicationHealthTests.cs` covers the rules, `ApplicationHealthServiceTests.cs` the timing, several workers and an Azure that doesn't answer, and `AzureApplicationCheckTests.cs` what the worker reads from Container Apps, Azure Monitor and the database server. `--azure-environment` breaks and repairs services and follows them on the canvas, in the lists and in the history.

`AzureApplicationProof` ran the worker's own check on 26 December 2026, against four services in a real environment. It saw every copy, the public address and the database server. Azure's first count of 25 failed requests came after about 190 seconds and was enough to call the service degraded, and the complete one after about 250. During an update, a version that failed and a rollback, none of 1,286 visits failed. `AzureDatabaseServerProof` stopped the database server. Azure said so within 5 seconds, and it ran again about 2 minutes after the start.

`AzureMailProof` switched the e-mail on for a small site in the same environment, took the site away and brought it back. Azure's rule said so 5.6 minutes after the site went, and 13.8 minutes after it was back. Because Azure tests every 15 minutes, both can take longer. The address of the test belonged to nobody, so it isn't proven that the e-mail arrives.
