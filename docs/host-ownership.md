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
The host supervises each API that it starts.
Use `cylon service stop api` to stop the current repository's supervised API.
Use `cylon service restart api` to restart that API without restarting the host.
The host retries a failed API recovery at one-second intervals, up to three times.
An explicit API start or restart resets the retry limit.
The status command reports API availability and the most recent failure when the host supports service status.
A bind failure includes the conflicting address in the failure details.
The host retains the most recent failure after recovery or an explicit service stop.
