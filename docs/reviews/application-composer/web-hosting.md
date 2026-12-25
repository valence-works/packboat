# Web application hosting on local Docker

A deployment manager wants two unrelated web applications to have stable addresses on this computer. The operator enables a loopback-only gateway once. Each application stays off the gateway until someone reviews and confirms a hostname. A hostname belongs to the local deployment environment and stays out of images and portable application definitions.

    Applications → Operate → Local websites
        Connect website → choose a subdomain and running HTTP service → review → confirm
        Open website → check the app and release in the browser
        Switch deployment → review → switch → check the previous deployment is retained
        Roll back → review → restore the prior destination
        Disconnect → review → remove the deployment independently

Operate shows both destinations side by side. A deployment's detail view links back to the same controls. Viewers can inspect the routes. Managers can change them. Back preserves an edit, Cancel discards it and a failed review leaves the form open.

## Try it locally

Use the [local test prerequisites](../../../README.md#exercise-the-first-slice), Docker, the .NET SDK, the web dependencies, Playwright Chromium and [Caddy](https://github.com/caddyserver/caddy/releases/tag/v2.11.9) on PATH. The test used Caddy v2.11.9. Alternatively, set PACKBOAT_CADDY and PORTAL_BROWSER_EXECUTABLE to absolute paths for Caddy and Chromium. Run the following from the repository root with NUPLANE_AZURE_PROOF unset.

```sh
npm --prefix src/Web run build
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web run test:e2e -- Sqlite --web-hosting --keep-preview --show-preview
```

The preview builds the [sample images](../../../samples/web-hosting/Dockerfile) in Docker, pushes to a disposable registry on loopback and deploys three independent applications through Packboat. It opens an isolated browser with a ready-to-use local workspace and two sites. Only the first two deployments have website addresses. Ports vary per run. Use the printed links for this run.

1. In **Applications → Operate**, open **North Pier Café** and **Wheelhouse Cycles** via their hostname links. Check the almond croissant and use the bicycle repair calculator.
2. On the café card choose **Switch deployment** and select **North Pier Café v2**. Review the current and replacement services, then confirm. Refresh the same café URL to see pistachio brioche. Check the bike shop independently.
3. Choose **Roll back** to return to the first menu. **Release previous** frees the spare deployment for removal. Both operations require review.
4. **Disconnect** removes the address and releases the deployments. It leaves containers and data in place. To connect again, choose **Connect website**, enter just `cafe`, select the first café deployment, review and confirm. To remove an unused deployment open it under **Application deployments**.
5. For a third site, deploy an image with a **Local HTTP** endpoint on the default Local Docker target. Once running it appears in the same selector. Bare TCP ports, private services, resources and other workspaces cannot be selected.

The local account is `pilot-owner@example.invalid` with the disposable password `nuplane-local-only`. Use a separate browser profile if another local preview is open. Stop the foreground preview with Ctrl+C to clean up its fixtures. Remove any extra workloads you deployed yourself in Packboat before stopping. Keep the fixture directory private. It contains the development issuer and other test material.

## HTTPS and trust

The [Caddyfile](../../../deploy/local-web/Caddyfile) listens on a single IPv4 loopback port for `*.packboat.localhost`. Caddy issues a private wildcard certificate and skips system trust installation. The isolated browser maps only this suffix to loopback and accepts the specific development certificate key. The test separately verifies the certificate chain and hostname with the generated CA. A normal browser may warn. Use the preview window or supply the printed root certificate to an individual client. Avoid changing global trust or disabling certificate verification.

To check the first site using the port and CA path printed by the preview, set HTTPS_PORT and ROOT_CA in your shell.

```sh
curl --noproxy '*' --cacert "$ROOT_CA" \
  --resolve "cafe.packboat.localhost:$HTTPS_PORT:127.0.0.1" \
  "https://cafe.packboat.localhost:$HTTPS_PORT/about"
```

For a manually configured development runner, set Runner__WebHosting__Port to an unused port from 1024 through 65535. Set Runner__WebHosting__Key to a fresh, random local secret of at least 32 characters. Pass that same port and secret to Caddy as PACKBOAT_HTTPS_PORT and PACKBOAT_GATEWAY_KEY. Set PACKBOAT_RUNNER_PORT to the loopback runner port and PACKBOAT_TLS_STORAGE to an absolute, owner-only directory. Launch Caddy with `caddy run --config deploy/local-web/Caddyfile`. Use separate credentials for the runner control API. The [local fixture](../../../tests/local-web-hosting.mjs) handles this setup automatically.

## Boundaries

- The [portal](../../../src/Portal/LocalDockerTarget.Websites.cs) issues a 15-minute review tied to the actor and workspace. The [runner](../../../src/Runner/LocalWebsites.cs) validates the approved service, digest, launch, readiness, address and routing revision on apply. Conflicting edits require a fresh review. Disconnect retains the last revision to reject a replay after the address is freed.
- Each request goes through a [Caddy authorization check](https://caddyserver.com/docs/caddyfile/directives/forward_auth) against the runner. Only a current, owned service can supply the upstream loopback port. An unclaimed address returns 404. A stopped service returns 503. If the runner is offline the gateway cannot resolve sites. This single-runner prototype favors checking live Docker state over throughput or high availability.
- Each deployment can belong to one website, including its rollback destination. A switch moves new requests to a separately deployed candidate. The last deployment is retained until released, replaced or disconnected. Rollback changes routing only. It does not undo database changes, terminate existing sessions or automatically build a new release.
- The gateway runs on the default local Docker target. Existing loopback HTTP ports remain available. Website visitors do not need a Packboat login. Applications must provide their own access control. No remote servers, Kubernetes ingress, public DNS or public certificate issuance are involved.

## Local evidence

Product revision `fdbd438` on `codex/packboat-consolidation` follows `e056afe`. The [hosting journey](../../../tests/web-hosting-journey.mjs) ran against the local SQLite portal, Keycloak, runner, disposable registry, Docker and Caddy on macOS. Run it without the preview flags to exercise the destructive steps on fresh fixtures.

```sh
npm --prefix src/Web run test:e2e -- Sqlite --web-hosting
```

- In [Operate](web-sites.png), a signed-in manager connected [the café](web-cafe.png) and [the bike shop](web-cycles.png) by hostname. Chromium exercised both sites and the price calculator. Keyboard and [375-pixel layout](web-narrow.png) checks passed.
- The [review](web-review.png) could be cancelled, then confirmed. A stopped candidate failed admission. The [switch](web-switched.png) changed the live menu. A runner restart preserved both routes. Rollback restored the original menu. Stopping that deployment returned 503 for just the café. Restarting it restored the same address.
- An outsider could not list the workspace's websites. Invalid labels, a second claim on an occupied address, a mismatched TLS server name, stale and altered tickets, and replay after disconnect were rejected. A routing header supplied by a client could not change the destination. The test checked the forwarded host, scheme, query string and absence of internal headers.
- Active and rollback deployments resisted removal. After disconnect the café returned 404 and the test removed both releases. The bike shop still answered correctly. The [result](web-result.json) records the digests and checks. The captured ports belong to the completed test run.
- The web build, .NET build, OCI registry checks and the separate local Docker Service Gallery journey passed. Orders stored a record in PostgreSQL, delivered it through RabbitMQ and used Redis. A second order completed after the PostgreSQL and Redis restart. The .NET build retained existing Aspire and NuGet advisory warnings.

An early run exposed stale controls immediately after releasing a rollback destination. Applying a change now returns the updated directory to the UI before the next action. The successful run includes immediate release followed by disconnect.
