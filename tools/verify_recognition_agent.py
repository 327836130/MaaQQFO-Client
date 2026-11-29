"""Exercise the C++ QQFO agent through the pinned runtime and a synthetic controller."""
import argparse
from contextlib import ExitStack, contextmanager
import ctypes as c
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

from native_smoke import bind


@contextmanager
def agent_session(framework, agent, runtime, scenario):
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

        host = subprocess.Popen([str(agent), '--offline-fixture', str(runtime), scenario, identifier],
                                stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)

        def stop_host():
            host.stdin.close()
            try:
                assert host.wait(timeout=5) == 0
            except subprocess.TimeoutExpired:
                host.kill()
                host.wait()
                raise
            finally:
                host.stdout.close()

        stack.callback(stop_host)
        assert host.stdout.readline().strip() == 'READY', 'C++ agent did not become ready'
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
        controller = bind(framework, 'MaaCustomControllerCreate', ptr, ptr, ptr)(callbacks, None)
        assert controller
        stack.callback(bind(framework, 'MaaControllerDestroy', None, ptr), controller)
        connection = bind(framework, 'MaaControllerPostConnection', job, ptr)(controller)
        assert bind(framework, 'MaaControllerWait', status, ptr, job)(controller, connection) == 3000
        tasker = make_tasker()
        stack.callback(bind(framework, 'MaaTaskerDestroy', None, ptr), tasker)
        assert tasker
        assert bind(framework, 'MaaTaskerBindResource', flag, ptr, ptr)(tasker, resource)
        assert bind(framework, 'MaaTaskerBindController', flag, ptr, ptr)(tasker, controller)

        def run(entry, expected, detail_expected=None):
            task = bind(framework, 'MaaTaskerPostTask', job, ptr, c.c_char_p, c.c_char_p)(tasker, entry, b'{}')
            assert bind(framework, 'MaaTaskerWait', status, ptr, job)(tasker, task) == 3000, (scenario, entry)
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

        yield run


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
    args = parser.parse_args()
    runtime, agent = args.runtime.resolve(), args.agent.resolve()
    if args.child:
        smoke(runtime, agent)
    else:
        with tempfile.TemporaryDirectory(prefix='qqfo-a7-') as temp:
            result = subprocess.run([sys.executable, str(Path(__file__).resolve()), str(runtime), str(agent), '--child'],
                                    cwd=temp, timeout=75)
            raise SystemExit(result.returncode)
