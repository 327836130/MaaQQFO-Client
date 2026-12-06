"""A8 V3 end-to-end offline check: QQFO_NavigatePlan runtime Pipeline injection.

Drives the real C# Agent through MaaFramework with a synthetic controller (no game
client, no binding). The planning action reads a temporary navigation config, builds
the bounded node chain, calls OverridePipeline + OverrideNext, and returns. The test
then verifies that Maa actually executes the injected nodes instead of ending the
task immediately at the planning node.

Run with Windows x64 Python:
  python tools/verify_a8_navigate_agent.py <runtime-dir> <agent-exe>
"""

import argparse
import ctypes as c
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]

MAPS = {
    "version": 1,
    "settings": {"step_distance": 1000, "tolerance": 100, "step_timeout_ms": 3000,
                 "map_transition_timeout_ms": 5000, "retry_distances": [1000, 500, 250],
                 "max_waypoints": 64, "max_nodes": 900, "path_budget": 250000},
    "maps": {"map_a": {"resource_key": "res_a", "flags_hash": "h", "name": "A",
                       "start_point": {"x": 0, "y": 0}}},
    "edges": [],
}

ROUTES = {"version": 1, "routes": []}


def prepare(workdir):
    pipeline = Path(workdir) / "bundle" / "pipeline"
    pipeline.mkdir(parents=True, exist_ok=True)
    source = ROOT / "QQFO" / "P81Resources" / "pipeline"
    for name in ("p81.json", "moveto.json", "navigate.json"):
        shutil.copyfile(source / name, pipeline / name)
    navigation = Path(workdir) / "navigation"
    navigation.mkdir(parents=True, exist_ok=True)
    (navigation / "maps.json").write_text(json.dumps(MAPS), encoding="utf-8")
    (navigation / "routes.json").write_text(json.dumps(ROUTES), encoding="utf-8")
    return navigation


def verify_replan(runtime, agent, workdir):
    """A mid-chain Custom Action (the runtime replan node) injects a second chain.

    The first planning action builds the exit segment; after the map switch the
    replan node senses the live landing position and injects the final leg. This
    checks that OverridePipeline + OverrideNext work from a node that is itself a
    `next` candidate, not just from the task entry.
    """
    from verify_recognition_agent import agent_session

    navigation = prepare(workdir)
    payload = json.dumps({
        "Test_C04_NavigateTo": {"action": "DoNothing", "next": ["A8_Replan_Node"],
                                "pre_delay": 0, "post_delay": 0},
        "A8_Replan_Node": {"action": "Custom", "custom_action": "QQFO_NavigatePlan",
                           "custom_action_param": {
                               "replan": True, "x": 200, "y": 0, "map_key": "map_a",
                               "from_x": 100, "from_y": 0, "from_map": "map_a",
                               "navigation_dir": str(navigation)},
                           "pre_delay": 0, "post_delay": 0},
    })
    live_dir = ROOT / "QQFO" / "P81Resources" / "navigation"
    live_payload = json.dumps({"Test_C04_NavigateTo": {"custom_action_param": {
        "x": 8884, "y": 2712, "map_key": "龙城南郊",
        "from_x": 8688, "from_y": 5000, "from_map": "龙城",
        "navigation_dir": str(live_dir)}}})
    seen = {}

    def check(text):
        reports = [json.loads(line.split(" ", 1)[1]) for line in text.splitlines()
                   if line.startswith("QQFO_NavigatePlan ")]
        assert reports and reports[0].get("success") is True and \
            reports[0].get("status") == "navigation_plan_ready", reports[:1]
        data = reports[0].get("data") or {}
        seen["nodes"] = data.get("nodeCount", 0)
        seen["entry"] = data.get("entry")
        seen["calls"] = [line.split(" ", 1)[0] for line in text.splitlines()
                         if line.startswith("QQFO_")]
        summaries = [(r.get("data") or {}).get("summary") or {} for r in reports]
        seen["live_summary"] = next((s for s in summaries if s.get("mode") == "target"), None)

    with os.add_dll_directory(str(runtime)):
        framework = c.CDLL(str(runtime / "MaaFramework.dll"))
        try:
            with agent_session(framework, agent, runtime, "", p81=True, check_log=check) as (run, _stop):
                status, _ = run(b"Test_C04_NavigateTo", None, expected_status=None,
                                param=payload, probe=[b"Nav_L000_Reach"])
                seen["status"] = status
                live_status, _ = run(b"Test_C04_NavigateTo", None, expected_status=None,
                                     param=live_payload)
                seen["live_status"] = live_status
        except OSError as error:
            if ((getattr(error, "winerror", None) or 0) & 0xFFFFFFFF) != 0xE06D7363:
                raise
    print(f"INFO  replan status={seen.get('status')} nodes={seen.get('nodes')} "
          f"entry={seen.get('entry')} calls={seen.get('calls')}")
    assert seen.get("nodes", 0) > 0, "replan action produced no injected chain"
    assert "QQFO_CheckReachable" in (seen.get("calls") or []), \
        "Maa did not execute the chain injected by a mid-chain Custom Action"
    print("PASS  mid-chain OverridePipeline + OverrideNext executes the runtime replan chain")
    live = seen.get("live_summary") or {}
    print(f"INFO  live maps.json: mode={live.get('mode')} "
          f"hops={live.get('hops')} legs={live.get('legs')} nodes={live.get('nodes')}")
    assert live.get("hops") == 1 and live.get("replan_pending") is True, \
        "shipped maps.json did not produce the one-hop cross-map plan"
    print("PASS  Agent loads the shipped maps.json (龙城 → 龙城南郊) at runtime")


def child(runtime, agent, workdir):
    from verify_recognition_agent import agent_session

    navigation = prepare(workdir)
    # MaaTaskerPostTask's third argument is a *pipeline override*, not raw action
    # parameters. Action parameters must be injected into the entry node definition.
    payload = json.dumps({"Test_C04_NavigateTo": {"custom_action_param": {
        "x": 200, "y": 0,
        "from_x": 0, "from_y": 0, "from_map": "map_a",
        "navigation_dir": str(navigation),
    }}})
    report = {}

    def check_log(text):
        calls = [line.split(" ", 1)[0] for line in text.splitlines() if line.startswith("QQFO_")]
        print(f"INFO  agent calls={calls}")
        report["agent_calls"] = calls
        lines = [line for line in text.splitlines() if line.startswith("QQFO_NavigatePlan ")]
        assert lines, "QQFO_NavigatePlan was never dispatched"
        result = json.loads(lines[0].split(" ", 1)[1])
        report.update(result)
        assert result.get("success") is True and result.get("status") == "navigation_plan_ready", result
        data = result.get("data") or {}
        assert data.get("entry"), "planning report has no chain entry"
        assert data.get("nodeCount", 0) > 0, "planning report has no generated nodes"
        assert isinstance(data.get("pipeline"), str) and data["pipeline"].startswith("{"), \
            "planning report has no pipeline override JSON"
        print(f"PASS  planning report: entry={data['entry']} nodes={data['nodeCount']}")

    with os.add_dll_directory(str(runtime)):
        framework = c.CDLL(str(runtime / "MaaFramework.dll"))
        try:
            with agent_session(framework, agent, runtime, "", p81=True, check_log=check_log) as (run, _stop):
                status, seen = run(
                    b"Test_C04_NavigateTo", None, expected_status=None, param=payload,
                    probe=[b"Test_C04_NavigateTo", b"Nav_L000_Reach", b"Nav_L000_Map",
                           b"Nav_L000_S1000", b"Nav_End"])
                print(f"INFO  task status={status}")
                print(f"INFO  node seen={seen}")
                # Control: a *task-level* pipeline override (PostTask's third argument)
                # that defines a brand-new node and points the entry at it.
                control = json.dumps({
                    "Test_C04_NavigateTo": {"action": "DoNothing", "next": ["A8_Probe_Node"],
                                            "pre_delay": 0, "post_delay": 0},
                    "A8_Probe_Node": {"action": "DoNothing", "pre_delay": 0, "post_delay": 0},
                })
                control_status, control_seen = run(
                    b"Test_C04_NavigateTo", None, expected_status=None, param=control,
                    probe=[b"A8_Probe_Node"])
                print(f"INFO  control status={control_status} control seen={control_seen}")
        except OSError as error:
            # Long-standing Maa native teardown exception; all business assertions
            # above (and check_log) already ran before this point.
            if ((getattr(error, "winerror", None) or 0) & 0xFFFFFFFF) != 0xE06D7363:
                raise
            print("INFO  known Maa teardown OSError 0xe06d7363 ignored")
    assert report, "planning report was not captured"
    calls = report.get("agent_calls") or []
    assert "QQFO_CheckReachable" in calls, "Maa never executed an injected R15 node"
    assert status == 4000, "chain failure (offline unbound) did not propagate to the task"
    assert control_seen["A8_Probe_Node"], "control: task-level override did not define a new node"
    print("PASS  OverridePipeline nodes were accepted and executed by Maa (R15 callbacks observed)")
    print("PASS  OverrideNext handed control from Test_C04_NavigateTo to the generated chain")
    print("PASS  chain failure propagates to the Maa task instead of being swallowed")
    print("PASS  control: MaaPostTask pipeline override defines brand-new nodes")
    verify_replan(runtime, agent, workdir)
    print("OFFLINE_PASS: A8 V3 planning action runtime injection (no game client, no binding)")


def main(runtime, agent):
    # The parent already set cwd to a temporary directory; agent_session loads the
    # bundle through the relative path "bundle".
    child(runtime.resolve(), agent.resolve(), Path.cwd())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runtime", type=Path)
    parser.add_argument("agent", type=Path)
    parser.add_argument("--child", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.child:
        main(args.runtime, args.agent)
    else:
        with tempfile.TemporaryDirectory(prefix="qqfo-a8-agent-parent-") as temp:
            result = subprocess.run(
                [sys.executable, str(Path(__file__).resolve()), str(args.runtime.resolve()),
                 str(args.agent.resolve()), "--child"],
                cwd=temp, timeout=150, capture_output=True, text=True, encoding="utf-8", errors="replace")
            print(result.stdout or "", end="")
            for line in (result.stderr or "").splitlines():
                if line.startswith(("Traceback", "AssertionError", "  File ", "    ", "OSError", "PASS", "INFO")):
                    print(line, file=sys.stderr)
            raise SystemExit(result.returncode)
