# RatioForge 1.2.8

RatioForge 1.2.8 sends the HTTP headers declared by each client profile and fixes the source address of session profiles. Updating is recommended if you use session profiles tied to a specific address, such as a VPN.

- Keep the source address of a session profile when it is currently absent, such as a disconnected VPN, instead of silently switching to automatic
- Send the headers and the HTTP version declared by the selected client profile to HTTP(S) trackers, in the declared order; previously only the `User-Agent` was used
- Show imported client profiles in the main window even when Settings is then cancelled
- Open Settings again when the default client is no longer in the catalog, and report profiles that cannot be loaded or written
- Reject a custom `clients.json` that contains a malformed header or an HTTP version other than `HTTP/1.0` or `HTTP/1.1`; earlier versions ignored these fields, so check your custom catalog if it is reported at startup

`Host` is always generated and sent first, and `Content-*` headers are not sent because an announce has no body.

HTTP and SOCKS proxies apply to HTTP(S) trackers. UDP trackers use direct UDP because those proxy protocols cannot relay BEP 15 datagrams through the current .NET transport.

The Lite executable requires the .NET 10 Runtime for the matching platform. The standard executable and archive are self-contained.
