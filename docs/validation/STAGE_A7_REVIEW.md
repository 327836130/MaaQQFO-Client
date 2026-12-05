# A7 C++ Agent recognition checkpoint

Status: IN_PROGRESS.

The x64 C++ Agent registers the six QQFO recognition names through the MaaFramework 5.14.3 Agent server. Its offline executable accepts a fixture explicitly and binds that immutable state to the Agent instance. The smoke uses actual Maa Agent IPC, a synthetic Custom Controller screenshot and a Maa tasker to run Pipeline branches. [Pinned Agent ABI](https://github.com/MaaXYZ/MaaFramework/blob/v5.14.3/include/MaaAgentServer/MaaAgentServerAPI.h)

`QQFO.PlayerPosition` reports world position and map resource. `QQFO.IsInMap` takes an exact map resource integer. `QQFO.AtPosition` takes an exact world position pair. The three `QQFO.Nearby*` recognitions take a positive integer radius in world units and use the closest evidenced entity observation in the same session and map. Missing targets or incompatible state return a miss. Position and query key are returned in recognition detail. The fixed hit rectangle is a boolean placeholder for condition nodes.

Run `tools/verify_recognition_agent.cmd`, then `python tools/verify_recognition_agent.py bin/AnyCPU/Release/runtimes/win-x64/native artifacts/a7-agent/agent.exe`. The smoke verifies three distinct branches, including an unavailable-state fallback, and uses native `And` node references. It also checks entity hits and misses and reads the actual Maa recognition detail for different simultaneously connected Agents. Windows CI runs the same smoke.

Live GameStateReader wiring, observation freshness policies and verified in-game branches remain open. A6 records the current Windows read-access blocker.
