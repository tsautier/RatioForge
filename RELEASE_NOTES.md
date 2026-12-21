# RatioForge 1.2.6

RatioForge 1.2.6 fixes two security issues and a lost tracker event. Updating is recommended.

- Reject deeply nested tracker responses, and responses larger than 1 MiB, instead of letting them crash the application or exhaust memory
- Redact passkeys in `udp://` tracker URLs from the activity panel, `debug.log`, and copied diagnostics; a `debug.log` written by an earlier version may still contain them, so check it before sharing
- Send the `completed` event even when the download finishes during another announce, and retry it with the next announce until a tracker accepts it
- Update Avalonia desktop packages to 12.2.1

HTTP and SOCKS proxies apply to HTTP(S) trackers. UDP trackers use direct UDP because those proxy protocols cannot relay BEP 15 datagrams through the current .NET transport.

The Lite executable requires the .NET 10 Runtime for the matching platform. The standard executable and archive are self-contained.
