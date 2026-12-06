"""Exercise the C++ QQFO agent through the pinned runtime and a synthetic controller."""
import argparse
from contextlib import ExitStack, contextmanager
import ctypes as c
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import math
from ctypes import wintypes

from native_smoke import bind


@contextmanager
def agent_session(framework, agent, runtime, scenario, p81=False, window=None, check_log=None):
    ptr, flag, job, status = c.c_void_p, c.c_uint8, c.c_int64, c.c_int32
    client_api = c.CDLL(str(runtime / 'MaaAgentClient.dll'))
    make_resource = bind(framework, 'MaaResourceCreate', ptr)
    make_tasker = bind(framework, 'MaaTaskerCreate', ptr)
    make_buffer = bind(framework, 'MaaStringBufferCreate', ptr)
    read_buffer = bind(framework, 'MaaStringBufferGet', c.c_char_p, ptr)
    make_client = bind(client_api, 'MaaAgentClientCreateV2', ptr, ptr)
    with ExitStack() as stack:
        resource = make_resource()
        stack.callback(bind(framework, 'MaaResourceDestroy', None, ptr), resource)
        detail = make_buffer()
        stack.callback(bind(framework, 'MaaStringBufferDestroy', None, ptr), detail)
        client = make_client(None)
        stack.callback(bind(client_api, 'MaaAgentClientDestroy', None, ptr), client)
        assert resource and client and detail
        post_bundle = bind(framework, 'MaaResourcePostBundle', job, ptr, c.c_char_p)
        assert bind(framework, 'MaaResourceWait', status, ptr, job)(resource, post_bundle(resource, b'bundle')) == 3000
        assert bind(client_api, 'MaaAgentClientBindResource', flag, ptr, ptr)(client, resource)
        assert bind(client_api, 'MaaAgentClientIdentifier', flag, ptr, ptr)(client, detail)
        identifier = read_buffer(detail).decode()
        assert bind(client_api, 'MaaAgentClientSetTimeout', flag, ptr, c.c_int64)(client, 5000)

        arguments = ['--stdio-lifetime', str(runtime), identifier] if p81 else ['--offline-fixture', str(runtime), scenario, identifier]
        host_log = Path(stack.enter_context(tempfile.TemporaryDirectory())) / 'agent.log'
        with host_log.open('wb') as output:
            host = subprocess.Popen([str(agent), *arguments], stdin=subprocess.PIPE, stdout=output)

        def stop_host():
            host.stdin.close()
            try:
                assert host.wait(timeout=5) == 0
                if check_log is not None:
                    check_log(host_log.read_text(encoding='utf-8'))
                elif p81:
                    action_echo = False
                    controller_info = False
                    unbound = set()
                    map_feedback = False
                    fixture_results = []
                    move_results = []
                    for line in host_log.read_text(encoding='utf-8').splitlines():
                        if line.startswith('QQFO_P831VerifyActionFixture '):
                            fixture_results.append(json.loads(line.split(' ', 1)[1]))
                        if line.startswith('QQFO_MoveTo '):
                            move_results.append(json.loads(line.split(' ', 1)[1]))
                        if line.strip() == 'QQFO_P81ProbeAction {"success":true,"status":"echo","data":97}':
                            action_echo = True
                        if line.startswith('QQFO_P81Controller '):
                            result = json.loads(line.split(' ', 1)[1])
                            assert json.loads(result['data'])['type'] == 'custom', result
                            controller_info = True
                        if line.startswith('QQFO_') and '"status":"unbound"' in line:
                            unbound.add(line.split(' ', 1)[0])
                        if line.startswith('info: CheckMap：当前未绑定人物'):
                            map_feedback = True
                        if line.startswith(('QQFO_FindClients ', 'QQFO_FindCharacters ')):
                            # Retain statuses without putting user process or character identities into CI logs.
                            name, result = line.split(' ', 1)
                            value = json.loads(result)
                            detail = value['data']
                            print(name, value['status'], detail['count'] if isinstance(detail, dict)
                                  else [character['status'] for character in detail])
                    assert action_echo, 'Action JSON echo missing'
                    assert controller_info, 'Remote Controller information missing'
                    assert all(name in unbound for name in P82_RECOS), unbound
                    assert map_feedback, 'MFA-readable map result missing'
                    statuses = [item['status'] for item in fixture_results]
                    assert statuses == ['fixture_completed'] * 116 + ['fixture_timeout', 'fixture_cancelled', 'fixture_completed'], statuses
                    assert [item['data']['verifiedResult'] for item in fixture_results] == [42] * 116 + [None, None, 42]
                    assert len({item['data']['requestId'] for item in fixture_results}) == 119
                    assert move_results == [{'success': False, 'status': 'unbound', 'data': None}], move_results
                    print('PASS QQFO_MoveTo dispatch: Maa reached the Agent and got an explicit unbound rejection')
            except subprocess.TimeoutExpired:
                host.kill()
                host.wait()
                raise

        stack.callback(stop_host)
        deadline = time.monotonic() + 5
        ready = 'P81_READY' if p81 else 'READY'
        while ready not in host_log.read_text(encoding='utf-8', errors='replace').splitlines():
            assert host.poll() is None and time.monotonic() < deadline, 'Agent did not become ready'
            time.sleep(0.02)
        if p81:
            list_names = bind(framework, 'MaaResourceGetNodeData', flag, ptr, c.c_char_p, ptr)
            spec = Path(__file__).resolve().parents[1] / 'QQFO/P81Resources/interface.json'
            for task in json.loads(spec.read_text(encoding='utf-8'))['task']:
                assert list_names(resource, task['entry'].encode(), detail), task['entry']
        assert bind(client_api, 'MaaAgentClientConnect', flag, ptr)(client)
        stack.callback(bind(client_api, 'MaaAgentClientDisconnect', flag, ptr), client)
        pixels = c.create_string_buffer(b'\x20\x40\x60' * 64)
        write_raw = bind(framework, 'MaaImageBufferSetRawData', flag, ptr, ptr, status, status, status)
        write_string = bind(framework, 'MaaStringBufferSet', flag, ptr, c.c_char_p)
        callbacks = (ptr * 21)()
        handlers = {
            0: c.CFUNCTYPE(flag, ptr)(lambda _: 1),
            1: c.CFUNCTYPE(flag, ptr)(lambda _: 1),
            2: c.CFUNCTYPE(flag, ptr, ptr)(lambda _, out: write_string(out, b'qqfo-offline-controller')),
            3: c.CFUNCTYPE(c.c_uint64, ptr)(lambda _: 0),
            6: c.CFUNCTYPE(flag, ptr, ptr)(lambda _, out: write_raw(out, pixels, 8, 8, 16)),
        }
        for index, handler in handlers.items():
            callbacks[index] = c.cast(handler, ptr)
        if window is None:
            controller = bind(framework, 'MaaCustomControllerCreate', ptr, ptr, ptr)(callbacks, None)
        else:
            u64 = c.c_uint64
            controller = bind(framework, 'MaaWin32ControllerCreate', ptr, ptr, u64, u64, u64)(window, 1, 4, 4)
        assert controller
        stack.callback(bind(framework, 'MaaControllerDestroy', None, ptr), controller)
        connection = bind(framework, 'MaaControllerPostConnection', job, ptr)(controller)
        assert bind(framework, 'MaaControllerWait', status, ptr, job)(controller, connection) == 3000
        tasker = make_tasker()
        stack.callback(bind(framework, 'MaaTaskerDestroy', None, ptr), tasker)
        assert tasker
        assert bind(framework, 'MaaTaskerBindResource', flag, ptr, ptr)(tasker, resource)
        assert bind(framework, 'MaaTaskerBindController', flag, ptr, ptr)(tasker, controller)

        def run(entry, expected, detail_expected=None, expected_status=3000, param=None, probe=None):
            payload = b'{}' if param is None else (param if isinstance(param, bytes) else param.encode('utf-8'))
            task = bind(framework, 'MaaTaskerPostTask', job, ptr, c.c_char_p, c.c_char_p)(tasker, entry, payload)
            task_status = bind(framework, 'MaaTaskerWait', status, ptr, job)(tasker, task)
            if expected_status is not None:
                assert task_status == expected_status, (scenario, entry, task_status)
            seen = None
            if probe is not None:
                latest = bind(framework, 'MaaTaskerGetLatestNode', flag, ptr, c.c_char_p, c.POINTER(job))
                seen = {}
                for name in probe:
                    node = job()
                    seen[name.decode() if isinstance(name, bytes) else name] = bool(
                        latest(tasker, name if isinstance(name, bytes) else name.encode(), c.byref(node)) and node.value)
            if expected is None:
                return (task_status, seen) if probe is not None else None
            get_node = bind(framework, 'MaaTaskerGetLatestNode', flag, ptr, c.c_char_p, c.POINTER(job))
            node = job()
            assert get_node(tasker, expected, c.byref(node)) and node.value, (scenario, expected)
            if detail_expected:
                reco = job()
                assert bind(framework, 'MaaTaskerGetNodeDetail', flag, ptr, job, ptr, ptr, ptr, ptr)(
                    tasker, node.value, None, c.byref(reco), None, None)
                assert bind(framework, 'MaaTaskerGetRecognitionDetail', flag, ptr, job, ptr, ptr, ptr, ptr, ptr, ptr, ptr)(
                    tasker, reco.value, None, None, None, None, detail, None, None)
                assert json.loads(read_buffer(detail))['best']['detail'] == detail_expected, read_buffer(detail)

        def stop_task(entry, observation_delay=0, while_running=None):
            post = bind(framework, 'MaaTaskerPostTask', job, ptr, c.c_char_p, c.c_char_p)
            running = bind(framework, 'MaaTaskerRunning', flag, ptr)
            wait = bind(framework, 'MaaTaskerWait', status, ptr, job)
            task = post(tasker, entry, b'{}')
            deadline = time.monotonic() + 4
            while not running(tasker) and time.monotonic() < deadline:
                time.sleep(0.01)
            assert running(tasker)
            if observation_delay:
                time.sleep(observation_delay)
            if while_running is not None:
                while_running()
            stop = bind(framework, 'MaaTaskerPostStop', job, ptr)(tasker)
            assert stop and wait(tasker, stop) == 3000
            wait(tasker, task)
            assert not running(tasker)

        yield (run, stop_task) if p81 else run


def verify_first_dialog(agent):
    user = c.WinDLL('user32', use_last_error=True)
    enum_windows = bind(user, 'EnumWindows', wintypes.BOOL, c.c_void_p, wintypes.LPARAM)
    get_pid = bind(user, 'GetWindowThreadProcessId', wintypes.DWORD, wintypes.HWND, c.POINTER(wintypes.DWORD))
    visible = bind(user, 'IsWindowVisible', wintypes.BOOL, wintypes.HWND)
    close = bind(user, 'PostMessageW', wintypes.BOOL, wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)
    startup = subprocess.STARTUPINFO(dwFlags=subprocess.STARTF_USESHOWWINDOW, wShowWindow=subprocess.SW_HIDE)
    with subprocess.Popen([str(agent), '--test-window'], startupinfo=startup, creationflags=subprocess.CREATE_NO_WINDOW,
                          stdout=subprocess.PIPE, text=True, encoding='utf-8') as fixture:
        @c.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        def find(hwnd, _):
            pid = wintypes.DWORD()
            get_pid(hwnd, c.byref(pid))
            if pid.value == fixture.pid and visible(hwnd):
                windows.append(hwnd)
            return True

        deadline = time.monotonic() + 8
        windows = []
        try:
            while not windows and fixture.poll() is None and time.monotonic() < deadline:
                enum_windows(find, 0)
                time.sleep(0.05)
            assert windows, 'Agent started with SW_HIDE did not show its first dialog'
            assert close(windows[0], 0x0010, 0, 0), c.get_last_error()
            stdout, _ = fixture.communicate(timeout=5)
            assert fixture.returncode == 0 and 'P81_DIALOG_VISIBLE True' in stdout, stdout
        finally:
            if fixture.poll() is None:
                fixture.kill()
    print('PASS: first dialog becomes visible when launched with MFA Agent hidden-window flags')


P82_RECOS = {'QQFO_CheckMap', 'QQFO_CheckPosition', 'QQFO_CheckAttribute', 'QQFO_CheckMoving', 'QQFO_CheckActionState',
             'QQFO_CheckTarget', 'QQFO_FindMonster', 'QQFO_FindNPC', 'QQFO_FindPlayer', 'QQFO_FindGroundItem',
             'QQFO_CheckReachable', 'QQFO_CheckCommandState', 'QQFO_CheckDialogue', 'QQFO_FindDialogueOption'}


def p81_smoke(runtime, agent):
    verify_first_dialog(agent)
    verify_character_lease(agent)
    resources = Path(__file__).resolve().parents[1] / 'QQFO/P81Resources/pipeline/p81.json'
    graph = json.loads(resources.read_text(encoding='utf-8'))
    perception = [node for node, spec in graph.items() if spec.get('custom_recognition') in P82_RECOS]
    graph.update({
        'Start': {'next': ['Probe'], 'post_delay': 0},
        'Probe': {'recognition': 'Custom', 'custom_recognition': 'QQFO_P81Probe',
                  'custom_recognition_param': {'nonce': 73}, 'action': 'Custom',
                  'custom_action': 'QQFO_P81ProbeAction', 'custom_action_param': {'nonce': 97}, 'post_delay': 0},
        'StopMe': {'next': ['Never'], 'post_delay': 0, 'timeout': -1, 'rate_limit': 20},
        'Never': {'recognition': 'Custom', 'custom_recognition': 'QQFO_P81Probe', 'custom_recognition_param': {}},
        'ControllerInfo': {'recognition': 'Custom', 'custom_recognition': 'QQFO_P81Controller', 'pre_delay': 0, 'post_delay': 0},
        'Measure': {'recognition': 'Custom', 'custom_recognition': 'QQFO_P81Timing', 'pre_delay': 0, 'post_delay': 0},
        'UnboundFallback': {'pre_delay': 0, 'post_delay': 0},
        'MoveToUnbound': {'action': 'Custom', 'custom_action': 'QQFO_MoveTo',
                          'pre_delay': 0, 'post_delay': 0},
        'FixtureTimeout': {'action': 'Custom', 'custom_action': 'QQFO_P831VerifyActionFixture',
                           'custom_action_param': {'delay_ms': 100, 'timeout_ms': 20}, 'pre_delay': 0},
        'FixtureStop': {'action': 'Custom', 'custom_action': 'QQFO_P831VerifyActionFixture',
                        'custom_action_param': {'delay_ms': 2000, 'timeout_ms': 4000}, 'pre_delay': 0},
    })
    for node in perception:
        raw_node = f'Raw_{node}'
        graph[raw_node] = dict(graph[node], next=[])
        graph[f'Exercise_{node}'] = {'pre_delay': 0, 'post_delay': 0, 'next': [raw_node, 'UnboundFallback']}
    pipeline = Path('bundle/pipeline')
    pipeline.mkdir(parents=True)
    (pipeline / 'p81.json').write_text(json.dumps(graph), encoding='utf-8')
    shutil.copyfile(resources.with_name('moveto.json'), pipeline / 'moveto.json')
    shutil.copyfile(resources.with_name('navigate.json'), pipeline / 'navigate.json')
    with os.add_dll_directory(str(runtime)):
        framework = c.CDLL(str(runtime / 'MaaFramework.dll'))
        with agent_session(framework, agent, runtime, '', p81=True) as (run, stop):
            run(b'Start', b'Probe', {'success': True, 'status': 'echo', 'data': 73})
            run(b'ControllerInfo', b'ControllerInfo')
            run(b'MoveToUnbound', None, expected_status=4000)
            run(b'Test_R01_FindClients', b'Test_R01_FindClients')
            run(b'Test_R02_FindCharacters', b'Test_R02_FindCharacters')
            run(b'Test_A03_UnbindCharacter', b'Test_A03_UnbindCharacter')
            for node in perception:
                run(f'Exercise_{node}'.encode(), b'UnboundFallback')
            for node in (b'Test_R05_CheckMap', b'Test_R11_FindMonster', b'Test_R14_FindGroundItem',
                         b'Test_R16_CheckDialogue', b'Test_R17_FindDialogueOption'):
                run(node, node, {'success': False, 'status': 'unbound', 'data': None})

            def measure():
                start = time.perf_counter_ns()
                run(b'Measure', b'Measure')
                return (time.perf_counter_ns() - start) / 1000

            cold = measure()
            for _ in range(15):
                measure()
            values = sorted(measure() for _ in range(100))
            percentiles = ' '.join(f'p{p}={values[math.ceil(p / 100 * len(values)) - 1]:.3f}' for p in (50, 95, 99))
            print(f'PERF Maa_empty_Custom_task us cold={cold:.3f} n={len(values)} {percentiles} max={values[-1]:.3f}')
            stop(b'StopMe')
            def measure_fixture():
                begun = time.perf_counter_ns()
                run(b'Test_P831_ActionFixture', b'Test_P831_ActionFixture')
                return (time.perf_counter_ns() - begun) / 1000

            first = measure_fixture()
            for _ in range(15):
                measure_fixture()
            steady = sorted(measure_fixture() for _ in range(100))
            print(f'PERF P831_fixture_Maa_task_us first={first:.3f} n=100 p50={steady[49]:.3f} '
                  f'p95={steady[94]:.3f} p99={steady[98]:.3f} max={steady[-1]:.3f}')
            run(b'FixtureTimeout', None, expected_status=4000)
            stop(b'FixtureStop', observation_delay=0.35)
            run(b'Test_P831_ActionFixture', b'Test_P831_ActionFixture')
    fixture_children = [subprocess.Popen([str(agent), '--action-fixture', json.dumps({'left': left, 'right': 4})],
                                         stdout=subprocess.PIPE, text=True, encoding='utf-8') for left in (7, 17)]
    receipts = [json.loads(child.communicate(timeout=5)[0])['data'] for child in fixture_children]
    assert all(child.returncode == 0 for child in fixture_children)
    assert [receipt['verifiedResult'] for receipt in receipts] == [11, 21]
    assert len({receipt['agentPid'] for receipt in receipts}) == 2
    print('PASS: P8.3.1 fixed arithmetic, repeated Maa requests, timeout, task stop and process isolation')
    print('OFFLINE_PASS: C# Agent IPC, JSON recognition and action, and Maa task stop')


def verify_character_lease(agent):
    with tempfile.TemporaryDirectory() as root, ExitStack() as stack:
        def child(name):
            process = subprocess.Popen([str(agent), '--lease-fixture', root, name], stdin=subprocess.PIPE,
                                       stdout=subprocess.PIPE, text=True, encoding='utf-8')
            def dispose():
                if process.poll() is None:
                    process.kill()
                process.communicate(timeout=5)
            stack.callback(dispose)
            return process

        a, b = child('configuration A'), child('configuration B')
        first, second = a.stdout.readline().strip(), b.stdout.readline().strip()
        assert (first, second) in (('ACQUIRED', 'OCCUPIED configuration A'), ('OCCUPIED configuration B', 'ACQUIRED')), (first, second)
        winner = a if first == 'ACQUIRED' else b
        winner.kill()
        winner.wait(timeout=5)
        replacement = child('configuration C')
        assert replacement.stdout.readline().strip() == 'ACQUIRED', 'stale owner record prevented rebinding'
        replacement.stdin.write('\n')
        replacement.stdin.flush()
        assert replacement.wait(timeout=5) == 0
    print('PASS: cross-process role contention and crash recovery')


def smoke(runtime, agent):
    def custom(name, parameter=None):
        return {'recognition': 'Custom', 'custom_recognition': 'QQFO.' + name,
                'custom_recognition_param': parameter, 'post_delay': 0}

    graph = {
        'Select': {'next': ['AtKnownPoint', 'Elsewhere', 'NoState'], 'post_delay': 0},
        'AtKnownPoint': {'recognition': 'And', 'all_of': ['IsHome', 'AtPoint'], 'post_delay': 0},
        'IsHome': custom('IsInMap', 37),
        'AtPoint': custom('AtPosition', [8087, 1572]),
        'Elsewhere': custom('IsInMap', 49),
        'NoState': {'post_delay': 0},
        'Position': {'next': ['ReadPosition', 'NoState'], 'post_delay': 0},
        'ReadPosition': custom('PlayerPosition'),
        'NpcSearch': {'next': ['NpcFound', 'NoNpc'], 'post_delay': 0},
        'NpcFound': custom('NearbyNPC', 300),
        'NoNpc': {'post_delay': 0},
        'MonsterSearch': {'next': ['MonsterFound', 'NoMonster'], 'post_delay': 0},
        'MonsterFound': custom('NearbyMonster', 5),
        'NoMonster': {'post_delay': 0},
        'ItemSearch': {'next': ['ItemFound', 'NoItem'], 'post_delay': 0},
        'ItemFound': custom('NearbyItem', 10),
        'NoItem': {'post_delay': 0},
    }
    pipeline = Path('bundle/pipeline')
    pipeline.mkdir(parents=True)
    (pipeline / 'a7.json').write_text(json.dumps(graph), encoding='utf-8')
    with os.add_dll_directory(str(runtime)), ExitStack() as stack:
        framework = c.CDLL(str(runtime / 'MaaFramework.dll'))
        first = stack.enter_context(agent_session(framework, agent, runtime, 'c1'))
        other = stack.enter_context(agent_session(framework, agent, runtime, 'other-map'))
        absent = stack.enter_context(agent_session(framework, agent, runtime, 'unavailable'))
        first(b'Select', b'AtKnownPoint')
        other(b'Select', b'Elsewhere')
        absent(b'Select', b'NoState')
        first(b'Position', b'ReadPosition', {'map_resource': 37, 'world_position': [8087, 1572], 'session_generation': 11})
        other(b'Position', b'ReadPosition', {'map_resource': 49, 'world_position': [90, 100], 'session_generation': 22})
        first(b'NpcSearch', b'NpcFound', {'map_resource': 37, 'world_position': [8087, 1572], 'session_generation': 11,
                                         'target_query_key': 0x649a, 'target_position_candidate': [7813, 1547]})
        other(b'NpcSearch', b'NoNpc')
        first(b'MonsterSearch', b'NoMonster')
        other(b'MonsterSearch', b'MonsterFound')
        first(b'ItemSearch', b'NoItem')
        other(b'ItemSearch', b'ItemFound')
    print('OFFLINE_PASS: three Maa Pipeline branches, six recognitions and isolated Agent snapshot details')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('runtime', type=Path)
    parser.add_argument('agent', type=Path)
    parser.add_argument('--child', action='store_true')
    parser.add_argument('--p81', action='store_true')
    args = parser.parse_args()
    runtime, agent = args.runtime.resolve(), args.agent.resolve()
    if args.child:
        (p81_smoke if args.p81 else smoke)(runtime, agent)
    else:
        with tempfile.TemporaryDirectory(prefix='qqfo-a7-') as temp:
            flags = ['--child', '--p81'] if args.p81 else ['--child']
            result = subprocess.run([sys.executable, str(Path(__file__).resolve()), str(runtime), str(agent), *flags],
                                    cwd=temp, timeout=75)
            raise SystemExit(result.returncode)
