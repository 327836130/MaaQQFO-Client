"""A8 V3 C-level offline verification of Maa Pipeline semantics.

No game process, no Agent process, no GUI: a synthetic 8x8 custom controller and
pure built-in Maa nodes are driven through MaaFramework.dll with ctypes.

Checks
  1. a dynamically generated chain of hundreds of nodes is accepted and fully executed;
  2. `next` candidates really fall through when a node's recognition fails;
  3. stopping in the middle of a long chain terminates cleanly and no later node runs.

Also asserts that the runtime exports MaaContextOverridePipeline / MaaContextOverrideNext,
which the C# planning action uses to inject the generated chain at runtime.

Run with Windows x64 Python:  python tools/verify_a8_pipeline.py <runtime-dir>
"""

import argparse
import ctypes as c
import json
import os
import subprocess
import sys
import tempfile
import time
from contextlib import ExitStack
from pathlib import Path


def bind(lib, name, result, *args):
    fn = getattr(lib, name)
    fn.restype, fn.argtypes = result, list(args)
    return fn


PTR = c.c_void_p
FLAG = c.c_uint8
JOB = c.c_int64
STATUS = c.c_int32
U64 = c.c_uint64


def write_bundle(bundle_dir, graph):
    pipeline = Path(bundle_dir) / "pipeline"
    pipeline.mkdir(parents=True, exist_ok=True)
    (pipeline / "a8.json").write_text(json.dumps(graph, ensure_ascii=False), encoding="utf-8")


def fast_node(next_name=None):
    node = {"action": "DoNothing", "pre_delay": 0, "post_delay": 0, "rate_limit": 1}
    if next_name:
        node["next"] = [next_name]
    return node


class Harness:
    """One MaaResource per bundle: nodes are loaded at PostBundle time, not lazily."""

    def __init__(self, runtime, bundle_dir):
        self.runtime = runtime.resolve()
        self.stack = ExitStack()
        os.add_dll_directory(str(self.runtime))
        self.fw = c.CDLL(str(self.runtime / "MaaFramework.dll"))
        self._build(bundle_dir)

    def _bind(self, name, result, *args):
        return bind(self.fw, name, result, *args)

    def _build(self, bundle_dir):
        stack = self.stack
        self.resource = self._bind("MaaResourceCreate", PTR)()
        stack.callback(self._bind("MaaResourceDestroy", None, PTR), self.resource)
        self.buffer = self._bind("MaaStringBufferCreate", PTR)()
        stack.callback(self._bind("MaaStringBufferDestroy", None, PTR), self.buffer)
        assert self.resource and self.buffer

        post_bundle = self._bind("MaaResourcePostBundle", JOB, PTR, c.c_char_p)
        wait_resource = self._bind("MaaResourceWait", STATUS, PTR, JOB)
        job = post_bundle(self.resource, str(bundle_dir).encode("utf-8"))
        assert wait_resource(self.resource, job) == 3000, f"bundle failed to load: {bundle_dir}"

        # Synthetic 8x8 controller, same shape as the one used by the p81 regression.
        pixels = c.create_string_buffer(b"\x20\x40\x60" * 64)
        write_raw = self._bind("MaaImageBufferSetRawData", FLAG, PTR, PTR, STATUS, STATUS, STATUS)
        write_string = self._bind("MaaStringBufferSet", FLAG, PTR, c.c_char_p)
        callbacks = (PTR * 21)()
        handlers = {
            0: c.CFUNCTYPE(FLAG, PTR)(lambda _: 1),
            1: c.CFUNCTYPE(FLAG, PTR)(lambda _: 1),
            2: c.CFUNCTYPE(FLAG, PTR, PTR)(lambda _, out: write_string(out, b"a8-offline-controller")),
            3: c.CFUNCTYPE(U64, PTR)(lambda _: 0),
            6: c.CFUNCTYPE(FLAG, PTR, PTR)(lambda _, out: write_raw(out, pixels, 8, 8, 16)),
        }
        self._handlers = handlers  # keep ctypes callbacks alive
        for index, handler in handlers.items():
            callbacks[index] = c.cast(handler, PTR)
        self._callbacks = callbacks
        controller = self._bind("MaaCustomControllerCreate", PTR, PTR, PTR)(callbacks, None)
        assert controller
        stack.callback(self._bind("MaaControllerDestroy", None, PTR), controller)
        assert self._bind("MaaControllerWait", STATUS, PTR, JOB)(
            controller, self._bind("MaaControllerPostConnection", JOB, PTR)(controller)) == 3000

        self.tasker = self._bind("MaaTaskerCreate", PTR)()
        stack.callback(self._bind("MaaTaskerDestroy", None, PTR), self.tasker)
        assert self.tasker
        assert self._bind("MaaTaskerBindResource", FLAG, PTR, PTR)(self.tasker, self.resource)
        assert self._bind("MaaTaskerBindController", FLAG, PTR, PTR)(self.tasker, controller)

        self.post_task = self._bind("MaaTaskerPostTask", JOB, PTR, c.c_char_p, c.c_char_p)
        self.wait_task = self._bind("MaaTaskerWait", STATUS, PTR, JOB)
        self.running = self._bind("MaaTaskerRunning", FLAG, PTR)
        self.post_stop = self._bind("MaaTaskerPostStop", JOB, PTR)
        self.get_node = self._bind("MaaTaskerGetLatestNode", FLAG, PTR, c.c_char_p, c.POINTER(JOB))
        self.version = self._bind("MaaVersion", c.c_char_p)().decode("utf-8")

    def close(self):
        self.stack.close()

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()

    def node_seen(self, name):
        node = JOB()
        return bool(self.get_node(self.tasker, name.encode(), c.byref(node)) and node.value)

    def run(self, entry):
        task = self.post_task(self.tasker, entry.encode(), b"{}")
        return self.wait_task(self.tasker, task)

    def last_chain_index(self, prefix, count):
        seen = [i for i in range(count) if self.node_seen(f"{prefix}_{i:04d}")]
        return max(seen) if seen else -1

    def assert_exports(self, names):
        for name in names:
            getattr(self.fw, name)
            print(f"PASS  export {name}")


def verify_exports(h):
    print(f"INFO  MaaFramework {h.version}")
    h.assert_exports(["MaaContextOverridePipeline", "MaaContextOverrideNext",
                      "MaaContextRunAction", "MaaContextRunRecognition", "MaaTaskerPostStop"])


def verify_large_chain(runtime, workdir, count=300):
    graph = {}
    prefix = "A8_Chain"
    for i in range(count):
        graph[f"{prefix}_{i:04d}"] = fast_node(f"{prefix}_{i + 1:04d}" if i + 1 < count else None)
    bundle = workdir / "c1" / "bundle"
    write_bundle(bundle, graph)
    with Harness(runtime, bundle) as h:
        verify_exports(h)
        status = h.run(f"{prefix}_0000")
        assert status == 3000, ("C1 task status", status)
        assert h.node_seen(f"{prefix}_{count - 1:04d}"), "chain tail was never executed"
        assert h.last_chain_index(prefix, count) == count - 1
        print(f"PASS  C1 generated chain of {count} nodes accepted and fully executed")


def verify_next_fallback(runtime, workdir):
    miss = lambda template: {"recognition": "TemplateMatch", "template": template,
                             "timeout": 40, "pre_delay": 0, "post_delay": 0, "rate_limit": 20}
    # Harness A: first candidate fails -> the second one must run.
    graph = {
        "A8_Fallback_Entry": {"next": ["A8_Fallback_Miss", "A8_Fallback_Hit"],
                              "pre_delay": 0, "post_delay": 0, "rate_limit": 1},
        "A8_Fallback_Miss": miss("__a8_absent_template__.png"),
        "A8_Fallback_Hit": fast_node(),
    }
    bundle = workdir / "c2a" / "bundle"
    write_bundle(bundle, graph)
    with Harness(runtime, bundle) as h:
        status = h.run("A8_Fallback_Entry")
        assert h.node_seen("A8_Fallback_Hit"), "next did not fall through to the second candidate"
        print(f"PASS  C2a next falls through to the second candidate when recognition fails (status={status})")

    # Harness B (fresh tasker, no shared node history): candidate order and exhaustion.
    graph = {
        "A8_Order": {"next": ["A8_Order_Hit", "A8_Order_Miss"],
                     "pre_delay": 0, "post_delay": 0, "rate_limit": 1},
        "A8_Order_Hit": fast_node(),
        "A8_Order_Miss": miss("__a8_absent_template__.png"),
        "A8_Exhaust": {"next": ["A8_Exhaust_Miss", "A8_Exhaust_Miss2"],
                       "pre_delay": 0, "post_delay": 0, "rate_limit": 1},
        "A8_Exhaust_Miss": miss("__a8_absent_template__.png"),
        "A8_Exhaust_Miss2": miss("__a8_absent_template_2__.png"),
    }
    bundle = workdir / "c2b" / "bundle"
    write_bundle(bundle, graph)
    with Harness(runtime, bundle) as h:
        order = h.run("A8_Order")
        assert h.node_seen("A8_Order_Hit") and not h.node_seen("A8_Order_Miss"), \
            "first successful candidate must stop the search"
        print(f"PASS  C2b first successful candidate wins, later candidates are not tried (status={order})")
        exhausted = h.run("A8_Exhaust")
        assert exhausted == 4000, ("exhausted next candidates must fail the task", exhausted)
        print(f"PASS  C2b exhausted next candidates fail the task (status={exhausted})")


def verify_fallback_after_current_failure(runtime, workdir):
    """Does Maa try `next` candidates when the CURRENT node's recognition fails?

    C2a/C2b only proved that candidates inside `next` are tried in order. A8's 500/250
    downgrade and the map-switch shortcut both rely on the *current* node failing and
    control falling through to the remaining candidates, which was never measured.
    """
    miss = lambda template: {"recognition": "TemplateMatch", "template": template,
                             "timeout": 100, "pre_delay": 0, "post_delay": 0, "rate_limit": 20}
    graph = {
        "A8_CurSuccess": {"action": "DoNothing", "next": ["A8_CurOk"],
                          "pre_delay": 0, "post_delay": 0, "rate_limit": 1},
        "A8_CurOk": fast_node(),
        "A8_CurFail": {**miss("__a8_cur_absent__.png"),
                       "next": ["A8_CurFallback", "A8_CurTerminal"]},
        "A8_CurFallback": fast_node(),
        "A8_CurTerminal": fast_node(),
    }
    bundle = workdir / "c4" / "bundle"
    write_bundle(bundle, graph)
    with Harness(runtime, bundle) as h:
        control = h.run("A8_CurSuccess")
        assert h.node_seen("A8_CurOk"), "control: a successful node must walk its next"
        status = h.run("A8_CurFail")
        fallback = h.node_seen("A8_CurFallback")
        terminal = h.node_seen("A8_CurTerminal")
        print(f"INFO  C4 current-node recognition failure: status={status} "
              f"fallback_seen={fallback} terminal_seen={terminal} (control={control})")
        assert status == 4000 or fallback or terminal, "current-node failure produced no observable outcome"
        print("PASS  C4 measured whether next candidates are reachable after a current-node failure")


def verify_stop(runtime, workdir, count=300, delay_ms=12, observe=0.35):
    graph = {}
    prefix = "A8_Long"
    for i in range(count):
        node = fast_node(f"{prefix}_{i + 1:04d}" if i + 1 < count else None)
        node["post_delay"] = delay_ms
        graph[f"{prefix}_{i:04d}"] = node
    bundle = workdir / "c3" / "bundle"
    write_bundle(bundle, graph)
    with Harness(runtime, bundle) as h:
        task = h.post_task(h.tasker, f"{prefix}_0000".encode(), b"{}")
        deadline = time.monotonic() + 4
        while not h.running(h.tasker) and time.monotonic() < deadline:
            time.sleep(0.01)
        assert h.running(h.tasker), "long chain did not start"
        time.sleep(observe)
        stop = h.post_stop(h.tasker)
        assert stop and h.wait_task(h.tasker, stop) == 3000
        h.wait_task(h.tasker, task)
        assert not h.running(h.tasker), "tasker still running after stop"
        stopped_at = h.last_chain_index(prefix, count)
        assert 0 <= stopped_at < count - 1, ("chain already finished before stop", stopped_at)
        time.sleep(0.25)
        assert h.last_chain_index(prefix, count) == stopped_at, "nodes kept running after stop"
        print(f"PASS  C3 long chain stopped at index {stopped_at}/{count - 1}; no later node ran")


def main(runtime):
    with tempfile.TemporaryDirectory(prefix="qqfo-a8-c-") as temp:
        workdir = Path(temp)
        verify_large_chain(runtime, workdir)
        verify_next_fallback(runtime, workdir)
        verify_fallback_after_current_failure(runtime, workdir)
        verify_stop(runtime, workdir)
    print("OFFLINE_PASS: A8 V3 C-level Maa Pipeline semantics (no Agent, no game client)")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runtime", type=Path)
    parser.add_argument("--child", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.child:
        main(args.runtime)
    else:
        with tempfile.TemporaryDirectory(prefix="qqfo-a8-parent-") as temp:
            result = subprocess.run(
                [sys.executable, str(Path(__file__).resolve()), str(args.runtime.resolve()), "--child"],
                cwd=temp, timeout=120, capture_output=True, text=True, encoding="utf-8", errors="replace")
            # Maa's per-frame vision logs are noisy; keep the verification lines only.
            for line in (result.stdout or "").splitlines():
                if line.startswith(("PASS", "INFO", "OFFLINE_PASS", "Traceback", "AssertionError",
                                    "  File ", "    ", "During handling", "subprocess")):
                    print(line)
            for line in (result.stderr or "").splitlines():
                if line.startswith(("Traceback", "AssertionError", "  File ", "    ", "PASS", "INFO")):
                    print(line, file=sys.stderr)
            raise SystemExit(result.returncode)
