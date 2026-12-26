# Navigation regression checklist (MappingTheRealm)

Run on both clients with MappingTheRealm only (vnavmesh disabled or removed). Baseline from the 12/25 vnavmesh runs:
rendezvous leg 0.03-3.9 s, exact leg about 0.8 s, aetheryte walk 18-25 y then world hop about 11 s,
about 70 s per character, and `trade: cancelling` was the only warning.

Pass bar for every case: no new WRN/ERR lines (log line `nav: route ... failed` counts), and no `vnavmesh` text in the log.

| # | Scenario | Pass if |
|---|---|---|
| R0 | `/tradesies navprobe` in an open area | Log shows busy flags during a walk, the result of stop then start, PathToArea end distance, snap count. Paste results into the migration doc (section 9.6). |
| R1 | Cold login, then Start (or a zone never built before: a build can take 3+ minutes) | Chip goes "building the mesh n%" then "ready". The wait gives up after 3 min with no change while building (60 s when not building) or 10 min total. |
| R2 | Move near the spot (tol 5) | `travel: arrived, distance` is 5 or less. Time similar to baseline. |
| R3 | Move to a random meeting point | `arrived, x y from the point` is 0.7 or less. Walk about 1 s. |
| R4 | Snapping, 20 picks | No `no walkable point found` warning. |
| R5 | Block the walk or press Stop mid-walk | Stuck restart logs `restarting the walk (n/2)` with no `Busy`. After the 2nd restart it fails cleanly. |
| R6 | Partner out of trade range | `stepping closer` nudge walks, stops when in range, trade window opens. |
| R7 | Aetheryte walk before a world hop, starting mounted | Dismounts, walks without mounting, hop about 11 s. |
| R8 | Zone change right after login | Status "waiting for the game", then proceeds. |
| R9 | Start an `/mtr` route by hand, then start a walk | Retries as Busy up to 3 times, then fails with the Busy message. No 90 s hang. |
| R10 | Stop button mid-walk | Route cancelled, nothing moves afterward, session ends cleanly. |
| R11 | Full run: Give, PAR, Collect over 8 characters | Summary amounts match the 12/25 run. About 70 s per character. No skips. |
| R12 | MappingTheRealm not loaded | Chip says not installed, Start logs a warning, walking waits 60 s then fails. |
| R13 | vnavmesh installed but disabled | Zero `vnavmesh` calls in the log. Run identical. |
| R14 | Alt that logs out in the inn room (Midgardsormr) | Log shows `login lock: ... set; waiting` then `cleared after Ns`, and the teleport starts on attempt 1 with no `teleport did not start` warning. |
