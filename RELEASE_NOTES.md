# RatioForge 1.2.9

RatioForge 1.2.9 makes network diagnostics reliable. Updating is recommended if you use that window: an unexpected tracker answer could raise an unhandled error there. Sessions and announces are unchanged.

- Report an unexpected tracker answer, an invalid source address or an incomplete proxy as a failed check instead of raising an unhandled error
- Stop each check after 15 seconds, including when a server accepts the connection without ever answering
- Try every address of a tracker, as announces do, instead of only the first one
- Report a proxy that refuses the credentials (HTTP 407) as a failure instead of a success
- Show a warning, not a failure, when only the proxy can resolve the tracker name
- Stop the remaining checks when the window is closed

HTTP and SOCKS proxies apply to HTTP(S) trackers. UDP trackers use direct UDP because those proxy protocols cannot relay BEP 15 datagrams through the current .NET transport.

The Lite executable requires the .NET 10 Runtime for the matching platform. The standard executable and archive are self-contained.
