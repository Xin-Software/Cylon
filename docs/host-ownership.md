# Host ownership

The host must hold `HostOwnership` for its lifetime.
All host candidates for a user use the same control directory.
The control directory is `.cylon` in the account's home directory.
On Linux, macOS, and FreeBSD, Cylon reads the home directory from the effective user's system account record.
The `HOME` environment variable has no effect on this lookup.
The `CYLON_HOME` setting has no effect on host ownership or discovery.

Discovery returns an identity hint, not proof that a host is ready.
A process can exit or replace its record during discovery.
The lifecycle must verify the identity through a host handshake before it uses an endpoint.
It must retry discovery when the handshake fails.
The lifecycle must never delete the lock file while another process can use it.
An unlocked identity record is stale and does not establish ownership.
A held lock without a published identity means the host is unavailable or still starting.
Stop retries discovery while the lock remains held and startup has not finished.

A start command registers a launch permit under the launch lock before it creates a host process.
The new process must claim that permit under the launch lock before it takes ownership.
Stop cancels any outstanding permit under the same lock.
The host removes any previous endpoint under the ownership lock before it publishes its identity.
The host listens on loopback and publishes its port in `host-endpoint`.
On Unix, the host creates the identity file with read and write permissions for the owner only.
Clients send the discovered identity with each request and verify the returned identity.
The host allows one second to read a request and send its response.
The endpoint and process ID files are hints and can remain after a process exits.
The ownership lock determines whether those hints can identify a running host.
Start and stop wait at most ten seconds for the host to become ready or release ownership.
The host starts its API on `http://127.0.0.1:5280`.
Set `CYLON_API_PORT` before starting the host to use a different fixed port.
Set `CYLON_HOME` before starting the host to change its API data directory.
The host keeps API process state under its control directory.
The API data directory defaults to `.cylon/api` in the account's home directory.

Run `cylon start` or `cylon status` outside a Git checkout to see host and API readiness.
Add `--host` to select the host API from a Git checkout.
Run `cylon service stop api` outside a Git checkout to stop the host API.
Run `cylon service restart api` outside a Git checkout to restart it.
Add `--host` to these service commands to target the host API from a Git checkout.
These commands also support the repository-local API when run in a checkout without `--host`.

The host waits before a recovery attempt and makes up to three attempts at one-second intervals.
An explicit API start or restart resets the retry limit.
Status shows the API as unavailable until it passes its health check.
A bind failure includes the conflicting address in the failure details.
The host retains the most recent failure after recovery or an explicit service stop.
