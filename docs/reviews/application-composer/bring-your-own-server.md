# Bring your own server · Linux pilot

An owner has a dedicated Linux machine and two independent HTTP applications. They want to publish one saved version at a time, see what becomes reachable and be able to restore a previous release.

    Environments → Web server → Add a server
        Name and DNS zone → get short-lived code → run installer on the host
        Waiting for Linux agent → see Docker, gateway, allowed repositories and last contact
    Applications → Web server
        Choose a saved version and hostname → review exposure, pin and health check → deploy
        Website → open address / update / roll back / disconnect → review → confirm
        Disconnected → reconnect or review removal of both releases

Use one focused server page with links from Environments and Applications. Keep the existing local deployment and saved definition paths. The owner establishes trust. Other members can see status. Hide the one-time code after pairing, allow cancellation while waiting and keep edits on back or failed review. Show offline and pending changes explicitly. A stale page cannot approve a different destination.

The agent calls out to the portal and accepts a limited set of website changes. It owns Docker and a dedicated Caddy gateway. Durable host configuration serves both sites without a running portal or agent. DNS stays manual. The pilot supports one server and one DNS zone per workspace, up to 32 hostnames and one stateless HTTP service per saved application. Reject unsupported inputs explicitly.

Prove the signed-in journey on an isolated local Linux machine, including distinct HTTPS hostnames, cross-workspace denial, failure before cutover, stale review, independent rollback and removal, and an outage of management services. Check narrow layouts, focus and keyboard actions. Use an internal issuer in the lab. Keep live hosts and public certificate issuance outside qualification.

## Operating boundary

This is an opt-in pilot for a **dedicated** Linux machine and trusted first-party images. One portal process controls one machine per workspace. The portal needs neither an SSH key nor a Docker socket for that machine. The agent has root access to the Docker engine. Trusting enrollment delegates the ability to run code in the allowed repository scope to workspace owners. Only enroll against a portal you operate and trust. Use an isolated host, a narrow read-only registry grant and a separate demo DNS zone. Review container egress and protect private networks and metadata services at the host boundary. This pilot does not sandbox hostile workloads.

The [agent](../../../deploy/server/packboat-server.py) uses the Python standard library, the local Docker CLI and systemd. The [portal](../../../src/Portal/WebServers.cs) keeps the last acknowledged state and one pending command in a private journal. It never receives registry credentials from the server. One-time pairing uses a random code valid for ten minutes. The agent generates a different credential and the portal keeps only its hash. Browser sessions and CSRF tokens cannot be used as agent credentials.

## Operator walkthrough

1. Set `WebServers__Directory` on the portal to a persistent absolute directory outside the web root, private to the portal account. Leave it unset to disable the feature. Run a single portal instance. Back up the journal with the application database and data-protection keys. For a loopback lab use Development mode and `WebServers__LocalTest=true`.
2. In **Applications → Design**, which works without a local runner, save each image as a separate version with one HTTP service. Use its container port, a path returning HTTP 2xx, and **Unless stopped**. Leave storage, resources and connections empty. Supply ordinary settings and secret names only. Choose images compatible with the host architecture that can run with all Linux capabilities dropped, no new privileges, a 512 MiB memory limit and at most 256 processes. Images declaring volumes are rejected.
3. In **Environments → Web server**, enter a name and a DNS zone. Choose **Get pairing code**. On a dedicated Linux host with Python 3.10+, rootful Docker and systemd, review the downloaded installer before running the displayed command. The installer prompts for a registry and repository or namespace such as `docker.io/exampleteam`, then asks for the pairing code without putting it into shell history. Configure any private pull access separately for root on that host. Allow outbound HTTPS to the portal, the gateway image source and the selected registry. Cancel setup and request another code if it expires.
4. For a future public trial, first confirm the host, firewall, ownership of both hostnames, backups and any existing listener on TCP 80/443. Use a valid HTTPS portal origin. Only after explicit approval, configure each DNS record manually and use the public installation mode. Public mode publishes ports 80 and 443 and relies on [Caddy automatic HTTPS](https://caddyserver.com/docs/automatic-https). The lab uses loopback port 8443, a private issuer and a reserved `.test` zone. It never modifies public DNS or system trust.
5. Once the agent reports **Online**, open **Applications → Web server → Deploy website**. Choose a saved version and a subdomain. Review the exact host, saved version, digest, port, HTTP check and inputs. For secrets, supply a JSON object with exactly those keys and string values in `/var/lib/packboat-server/secrets/<application-id>/<version>.json` on the host. Create the parent directory as root with mode 0700 and the file with mode 0600. Keep values single-line. Docker administrators can inspect the resulting environment. The portal and agent journals contain names only for protected inputs.
6. Confirm and wait for acknowledgement. **HTTP ready** reports the private backend check. Verify public DNS, certificate validity and the user journey separately from an external client before directing users to a site. Deploy the second application independently. **Update** checks a different saved version before switching. **Roll back** restores the retained release. A successful later update retires the older fallback. This restores code and configuration, with no data migration or database recovery.
7. **Disconnect** removes routing for new requests and keeps containers running. **Reconnect** checks the release again. Only **Remove website** after disconnection removes its containers and private networks. It leaves the image cache, operator-provided secret files and Caddy state intact. Remove DNS records separately. When no websites or changes remain, **Forget server → Revoke access** disables synchronization. This leaves software installed. For a disposable lab, destroy the VM. For a dedicated host, stop and disable `packboat-server.service`, verify the gateway identity before retiring it, and protect any retained secrets or certificate keys.

### Failure and recovery

Reviews expire in ten minutes, bind to the owner, workspace and server revision, and cannot be reused after a change. The agent rejects work that did not start within five minutes. A missing secret, inaccessible image or failed HTTP check leaves the prior route selected. The agent records pending cleanup and persists local state before acknowledging changes. Docker starts the gateway and containers independently of Packboat. Caddy reads the last saved configuration on restart. The agent reconciles an interrupted reload to its committed journal when it starts.

After 30 seconds without contact, Packboat displays **Offline** and prevents new changes. A long image pull can also delay a heartbeat. Restore connectivity, check `systemctl status packboat-server`, `journalctl -u packboat-server`, Docker and Caddy, and wait for synchronization before retrying. Do not copy a journal to another engine or re-pair over an existing installation. Lost state or a mismatched journal needs operator reconciliation. There is no automatic failover, certificate monitoring, DNS automation, host provisioning or self-service credential rotation in this pilot.


## Repeat the local proof

Follow the [first-slice prerequisites](../../../README.md#exercise-the-first-slice). This qualification used macOS on Apple silicon, Lima 2.3.2 with VZ, Debian 12, an independent Linux arm64 Docker engine and the [pinned Caddy image](https://hub.docker.com/_/caddy). Use a new disposable VM for each run. The harness requires an explicit marker in that guest, refuses an existing installation, and uses no mounted host folders. It uses two loopback relays inside the guest for this test's portal and temporary registry. Leave host port 8443 available for Lima forwarding.

```sh
unset NUPLANE_AZURE_PROOF
export LIMA_HOME="$(mktemp -d /tmp/pb-web.XXXXXX)"
export PACKBOAT_LAB_MACHINE=pbweb
limactl start -y --name=pbweb --vm-type=vz --cpus=2 --memory=3 --disk=14 \
  --mount-none --containerd=none template:debian-12
limactl shell --workdir=/tmp pbweb sudo sh -ec '
  apt-get update
  DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends docker.io python3 ca-certificates socat curl
  systemctl enable --now docker
  touch /root/pbweb-disposable'
npm --prefix src/Web run build
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web run test:e2e -- Sqlite --web-server
```

For an interactive demo, append `--keep-preview --show-preview` to the last command on a fresh lab. It requires a full Chromium installation. If only Playwright’s headless shell is available, set `PORTAL_BROWSER_EXECUTABLE` to the absolute path of a compatible Chrome for Testing executable. The preview stops before the destructive recovery checks and leaves a signed-in browser with both sites open. Choose **North Pier Café → Update → v2**. Review and confirm, reload the café to see the new special, then roll back. Cycles should be unchanged. This preview prepares a disposable local demo secret for v2. The preview configures host resolution and trusts the verified leaf certificate keys only in its isolated Chromium profile. No change to the Mac hosts file or global trust store is needed.

Close the preview browser or interrupt the harness to stop its portal and registry. The server is independent and remains installed. Check `limactl list` in the same disposable `LIMA_HOME`. Only after confirming that `pbweb` is this disposable fixture, use `limactl stop pbweb` followed by `limactl delete pbweb` to discard the VM and its data.

## Evidence and limits

Product revision `4d2c078` on `codex/packboat-consolidation` adds the [server API](../../../src/Portal/WebServerEndpoints.cs), [server page](../../../src/Web/src/runtime/WebServer.tsx) and [local end-to-end harness](../../../tests/web-server.mjs). The [receipt](server-result.json) records the app digests and target. The two apps came from the [sample directory](../../../samples/web-hosting), separate from customer applications.

- The signed-in owner used **Environments → Web server**, keyboard submission, one-time pairing and the embedded installer. An unrelated workspace, missing CSRF token, wrong code, code reuse and an agent heartbeat using the pairing code were rejected.
- The owner chose saved versions, checked the review, returned to the preserved draft and confirmed. A stale ticket, duplicate label, nested host, unapproved repository and definition with storage were rejected.
- The guest verified each HTTPS response against its private CA, including the original host, path, query and forwarded scheme. Mismatched SNI and Host returned 421. Chromium verified the café special and the cycle shop calculator. Desktop and 390-pixel layouts fit without horizontal scrolling.
- Missing secret material prevented the update. Supplying the version-specific file allowed v2. The protected value was absent from the returned status and both journals. A subsequent failed readiness check retained v2 and the second website. Rollback restored v1.
- Both websites answered while the portal, runner and agent were stopped. Both recovered after restarting Docker with management still down. The portal rejected a review while the agent was offline. Restarting the agent restored control. A connected site could not be removed, and the server could not be forgotten with sites present. Disconnect, reconnect and selective removal left Cycles serving and only its private network and the gateway.
- During development an isolated OrbStack VM refused nested containers. The lab moved to a separate Lima VM. An early browser test missed the version picker until it used the accessible combobox role. A separate cold boot of that VM on the earlier iteration also restored the remaining site with the portal down. The repeatable suite restarts Docker and the management processes.
- The TypeScript/Vite and .NET builds, OCI registry checks and existing local HTTPS hosting journey passed. Caddy also parsed a two-site public configuration offline with a formatting warning. This check did not start a public listener or request certificates. The .NET build retained NU1903 warnings for YamlDotNet and Microsoft.Bcl.Cryptography and ASPIRE010 for the Aspire bundle. Resolve dependency advisories before considering production use.

This evidence covers local HTTPS, an isolated Linux Docker host and an ephemeral registry. Public DNS, public certificate issuance and renewal, private registry authentication on the guest, other distributions, amd64, a real operator host, customer images, cloud resources and production load remain unverified. No staging, publication or live deployment was requested or performed.

[Add server](server-add.png) · [Review a deployment](server-review.png) · [Manage both sites](server-sites.png) · [Phone layout](server-mobile.png)
