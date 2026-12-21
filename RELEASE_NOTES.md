# RatioForge 1.2.7

RatioForge 1.2.7 makes every client profile editable and fixes the BitTyrant 1.1 profile.

- Move all 65 built-in client profiles to `clients.json`: exporting the catalog from Settings now includes the 53 older profiles, which were previously fixed in code
- Fix the `User-Agent` that the BitTyrant 1.1 profile sends to HTTP trackers; it contained the other header lines of the profile
- List profiles added by a custom catalog after all built-in ones
- Update Avalonia desktop packages to 12.2.2

Apart from BitTyrant 1.1, announces and generated identities keep the same format, and saved settings keep working.

HTTP and SOCKS proxies apply to HTTP(S) trackers. UDP trackers use direct UDP because those proxy protocols cannot relay BEP 15 datagrams through the current .NET transport.

The Lite executable requires the .NET 10 Runtime for the matching platform. The standard executable and archive are self-contained.
