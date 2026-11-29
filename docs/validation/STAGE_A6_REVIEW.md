# A6 GameStateReader checkpoint

Status: IN_PROGRESS.

The C++ reader consumes exact reads from a source tied to a specific PID, process creation time and session generation. It validates the C1 player layout and grid header, and checks the scene links again after sampling the world coordinates. Consumers can share a short-lived snapshot from this reader; changes to scene, role, map resource or process identity invalidate its cache. Failed samples carry a status and no cached position. Resource number refers to the client map resource.

Run `tools/verify_game_state.cmd` to build and run the Windows synthetic isolation regression. It covers two process identities, process reuse, stale reads, world coordinate signs, map change during sampling, and cache invalidation. Hosted CI runs the same synthetic test.

For the recorded-byte replay, run `python tools/extract_c1_state_replay.py <original-C1-json> artifacts/a6-state/c1.txt`, then `artifacts/a6-state/state.exe artifacts/a6-state/c1.txt`. The extractor verifies the archive SHA256 against the migration inventory. The local replay recovered world point `(8087, 1572)` and map resource `37` from the archived bytes.

The Q registry sampler reads the evidenced half-open pointer range in two passes and rejects a changed scene, range, member or query field. Results include slot, optional module-relative vtable, raw query key, raw filter and local-role match. The 4096-slot ceiling is a read budget. No object address is exported in the snapshot, and query keys do not serve as persistent identities. Synthetic regression covers a member removed between passes, malformed bounds and separate sessions with different keys.

The hash-verified C1 replay also reproduced all three Q members and query keys. C1 vtable and query fields establish membership and lookup behavior. Replay read archived bytes only.

The Windows memory source opens a process with query, synchronization and read access. It verifies process creation time once against the session and retains that process handle. Reads require an exact byte count and a current session. The Windows regression reads a known word in test-owned memory, rejects a range spanning an inaccessible page, and checks that a terminated child process invalidates its source.

The archived C1/C2 decoder identifies the named NPC 容大胖子, monster 粉粉兔 and dropped item 兔毛 by observed vtable RVA and exact GBK text. The item additionally requires category 3 and resource key 4101. Position remains a candidate observation. An unreadable position leaves it unset. Registry publication checks both passes for stable identity and uses the latest available position. Run `python tools/extract_c2_entity_replay.py <scene_objects-archive-directory> artifacts/a6-state/entities.txt`, then `artifacts/a6-state/state.exe --entity-replay artifacts/a6-state/entities.txt`. The hashes and decoded values passed locally. Client version qualification, live sampling, broader entity coverage, native map identity and permanent character ID remain open.

On 2026-11-29, Windows reported a responding QQ幻想 window. Using basic query access, the executable backing that process matched the earlier file SHA256 `dcc3ae399b6f656b1771892f1ea0fabf9d357a6b6f5f2492d9982c3208b1ef28`. The C1 recorded runtime instruction bytes differ from those at the same RVA in the on-disk image.

The runtime qualification checks the observed image size and two instruction spans reconstructed from the hash-verified C1 disassembly. Synthetic tests distinguish matching layout, mismatch, unreadable bytes and stale sessions. To reproduce the one-shot diagnostic, run `artifacts/a6-state/state.exe --qualify-client <QQFO-pid>` after building with `tools/verify_game_state.cmd`. The live invocation reported `SESSION_UNAVAILABLE read_open_error=5` before any memory read. Runtime layout and scene sampling remain unverified in the current environment.
