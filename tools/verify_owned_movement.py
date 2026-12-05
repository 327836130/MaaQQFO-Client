"""Verify the packaged x86 fixture through the pinned Maa runtime."""
import ctypes as c
from ctypes import wintypes as w
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
from contextlib import ExitStack, contextmanager

from native_smoke import bind
from verify_recognition_agent import agent_session


@contextmanager
def fixture(executable):
    user = c.WinDLL('user32', use_last_error=True)
    enum = bind(user, 'EnumWindows', w.BOOL, c.c_void_p, w.LPARAM)
    thread = bind(user, 'GetWindowThreadProcessId', w.DWORD, w.HWND, c.POINTER(w.DWORD))
    visible = bind(user, 'IsWindowVisible', w.BOOL, w.HWND)
    close = bind(user, 'PostMessageW', w.BOOL, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
    owner = subprocess.Popen([str(executable)], creationflags=subprocess.CREATE_NO_WINDOW)
    found = []

    @c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
    def collect(window, _):
        pid = w.DWORD()
        tid = thread(window, c.byref(pid))
        if pid.value == owner.pid and visible(window):
            found.append((window, tid))
        return True

    try:
        deadline = time.monotonic() + 5
        while not found:
            assert owner.poll() is None and time.monotonic() < deadline, 'Fixture did not create its window'
            enum(collect, 0)
            if not found:
                time.sleep(0.02)
        yield (*found[0], owner.pid)
    finally:
        if found:
            close(found[0][0], 0x10, 0, 0)
        try:
            owner.wait(timeout=5)
        except subprocess.TimeoutExpired:
            owner.kill()
            owner.wait()


def receipts(output, pid, thread):
    prefix = 'QQFO_MoveToFixture '
    values = [json.loads(line[len(prefix):]) for line in output.splitlines() if line.startswith(prefix)]
    for value in values:
        data = value['data']
        assert data['pid'] == pid, value
        assert data['executor'] == 'owned_window', value
        assert data['final']['executionThread'] == thread, value
    assert len({value['data']['requestId'] for value in values}) == len(values)
    return values


def command(agent, hwnd, request):
    return subprocess.run([str(agent), '--move-fixture', str(hwnd), request],
                          capture_output=True, text=True, timeout=5)


def observe(framework, agent, runtime, first, second):
    first_window, first_thread, first_pid = first
    second_window, second_thread, second_pid = second
    primary, secondary = [], []

    def competing_request():
        contender = command(agent, first_window, '{"x":111,"y":222}')
        assert contender.returncode == 1 and json.loads(contender.stdout)['status'] == 'fixture_occupied', contender

    with ExitStack() as stack:
        run, stop = stack.enter_context(agent_session(framework, agent, runtime, 'movement-a', p81=True,
            window=first_window, check_log=lambda output: primary.extend(receipts(output, first_pid, first_thread))))
        run_second, _ = stack.enter_context(agent_session(framework, agent, runtime, 'movement-b', p81=True,
            window=second_window, check_log=lambda output: secondary.extend(receipts(output, second_pid, second_thread))))
        run(b'Test_P612_MoveRelative', b'Test_P612_MoveRelative')
        run(b'Test_P612_MoveAbsolute', b'Test_P612_MoveAbsolute')
        run(b'Test_P612_MoveAbsolute', b'Test_P612_MoveAbsolute')
        run(b'FixtureDeadline', None, expected_status=4000)
        stop(b'FixtureStop', 0.2, while_running=competing_request)
        run(b'Test_P612_MoveAbsolute', b'Test_P612_MoveAbsolute')
        run_second(b'Test_P612_MoveRelative', b'Test_P612_MoveRelative')

    assert [v['status'] for v in primary] == [
        'fixture_arrived', 'fixture_arrived', 'fixture_already_at_target', 'fixture_timeout',
        'fixture_cancelled', 'fixture_arrived'], primary
    assert [v['data']['final']['requests'] for v in primary] == [1, 2, 2, 3, 4, 5], primary
    assert [v['data']['outcome'] for v in primary] == [
        'Completed', 'Completed', 'Completed', 'TimedOut', 'Cancelled', 'Completed'], primary
    assert primary[0]['data']['phase'] == 'Returned' and primary[2]['data']['phase'] == 'Validated', primary
    assert primary[0]['data']['observedIntermediate'], primary
    assert primary[0]['data']['start'] == {'x': 80, 'y': 90}, primary
    assert primary[0]['data']['final']['position'] == {'x': 200, 'y': 90}, primary
    assert primary[-1]['data']['final']['position'] == {'x': 240, 'y': 180}, primary
    assert all(v['data']['stopConfirmed'] for v in primary[3:5]), primary
    assert len(secondary) == 1 and secondary[0]['status'] == 'fixture_arrived', secondary
    assert secondary[0]['data']['start'] == {'x': 80, 'y': 90}, secondary
    assert secondary[0]['data']['final']['requests'] == 1, secondary
    print('PASS P612 Maa Win32/Custom: relative, absolute, intermediate, no-op, same-window exclusion, timeout, stop, reuse and two-window isolation')
    print(json.dumps({'first': primary, 'second': secondary}))


def main(package):
    fixture_exe = package / 'MoveToFixture.exe'
    agent = package / 'p81-agent/QQFO.P81Agent.exe'
    runtime = package / 'runtimes/win-x64/native'
    subprocess.run([str(fixture_exe), '--self-test'], check=True, timeout=5)
    with tempfile.TemporaryDirectory(prefix='qqfo-p612-') as temp, os.add_dll_directory(str(runtime)):
        previous = Path.cwd()
        try:
            os.chdir(temp)
            pipeline = Path('bundle/pipeline')
            shutil.copytree(package / 'p81-resource/pipeline', pipeline)
            fault_nodes = {
                name: {'action': 'Custom', 'custom_action': 'QQFO_MoveToFixture', 'pre_delay': 0, 'post_delay': 0,
                       'custom_action_param': {'x': 1000, 'y': 1000, 'timeout_ms': timeout}}
                for name, timeout in [('FixtureDeadline', 350), ('FixtureStop', 4000)]}
            (pipeline / 'owned-test-only.json').write_text(json.dumps(fault_nodes), encoding='utf-8')
            framework = c.CDLL(str(runtime / 'MaaFramework.dll'))
            with fixture(fixture_exe) as first, fixture(fixture_exe) as second:
                observe(framework, agent, runtime, first, second)
            disconnected = command(agent, first[0], '{"x":10,"y":10}')
            assert disconnected.returncode == 1 and json.loads(disconnected.stdout)['status'] == 'fixture_window_required'
            with fixture(fixture_exe) as fresh:
                invalid = command(agent, fresh[0], '{"x":90}')
                assert invalid.returncode == 1 and json.loads(invalid.stdout)['status'] == 'invalid_parameter'
                reconnect = subprocess.run([str(agent), '--move-fixture-file', str(fresh[0]),
                                            str(package / 'fixture-config/absolute.json')],
                                           capture_output=True, text=True, timeout=5)
                assert reconnect.returncode == 0 and json.loads(reconnect.stdout)['status'] == 'fixture_arrived'
                for payload in (
                    '{"x":1.5,"y":0}', '{"x":0,"y":0,"timeout_ms":0}',
                    '{"x":0,"y":0,"coordinate_space":"screen"}',
                ):
                    rejected = command(agent, fresh[0], payload)
                    assert rejected.returncode == 1 and json.loads(rejected.stdout)['status'] == 'invalid_parameter'
                outside = command(agent, fresh[0], '{"mode":"relative","x":-1000,"y":0}')
                assert outside.returncode == 1 and json.loads(outside.stdout)['status'] == 'fixture_out_of_bounds'
                zero = command(agent, fresh[0], '{"mode":"relative","x":0,"y":0}')
                zero_result = json.loads(zero.stdout)
                assert zero.returncode == 0 and zero_result['status'] == 'fixture_already_at_target', zero_result
                assert zero_result['data']['final']['requests'] == 1, zero_result
                backwards = command(agent, fresh[0], '{"mode":"relative","x":-120,"y":-20}')
                result = json.loads(backwards.stdout)
                assert backwards.returncode == 0 and result['status'] == 'fixture_arrived', result
                assert result['data']['final']['position'] == {'x': 120, 'y': 160}, result
                assert result['data']['final']['requests'] == 2, result
            print('PASS P612 independent host: missing parameter, stale window rejection and new process connection')
            print('PASS P612 owned window parameters: negative and zero delta, bounds and invalid inputs')
        finally:
            os.chdir(previous)


if __name__ == '__main__':
    main(Path(sys.argv[1]).resolve())
