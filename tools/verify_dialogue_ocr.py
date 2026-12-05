"""Run the pinned MaaFramework OCR on a saved image without a game controller."""
import argparse
from contextlib import ExitStack
import ctypes as c
import json
import os
from pathlib import Path

from native_smoke import bind


def recognize(runtime, bundle, image, roi):
    ptr, flag, job, status = c.c_void_p, c.c_uint8, c.c_int64, c.c_int32
    pixels = c.create_string_buffer(image)
    with os.add_dll_directory(str(runtime)), ExitStack() as stack:
        api = c.CDLL(str(runtime / 'MaaFramework.dll'))

        def create(name):
            handle = bind(api, f'{name}Create', ptr)()
            assert handle, name
            stack.callback(bind(api, f'{name}Destroy', None, ptr), handle)
            return handle

        resource = create('MaaResource')
        detail = create('MaaStringBuffer')
        bundle_job = bind(api, 'MaaResourcePostBundle', job, ptr, c.c_char_p)(resource, str(bundle).encode())
        assert bind(api, 'MaaResourceWait', status, ptr, job)(resource, bundle_job) == 3000
        graph = {'DialogueOptions': {'recognition': 'OCR', 'roi': roi, 'order_by': 'Vertical', 'post_delay': 0}}
        assert bind(api, 'MaaResourceOverridePipeline', flag, ptr, c.c_char_p)(resource, json.dumps(graph).encode())
        put_image = bind(api, 'MaaImageBufferSetEncoded', flag, ptr, ptr, c.c_uint64)
        callbacks = (ptr * 21)()
        connect = c.CFUNCTYPE(flag, ptr)(lambda _: 1)
        put_string = bind(api, 'MaaStringBufferSet', flag, ptr, c.c_char_p)
        uuid = c.CFUNCTYPE(flag, ptr, ptr)(lambda _, output: put_string(output, b'qqfo-dialogue-ocr-fixture'))
        screenshot = c.CFUNCTYPE(flag, ptr, ptr)(lambda _, output: put_image(output, pixels, len(image)))
        callbacks[0], callbacks[2], callbacks[6] = c.cast(connect, ptr), c.cast(uuid, ptr), c.cast(screenshot, ptr)
        controller = bind(api, 'MaaCustomControllerCreate', ptr, ptr, ptr)(callbacks, None)
        assert controller
        stack.callback(bind(api, 'MaaControllerDestroy', None, ptr), controller)
        raw = flag(1)
        assert bind(api, 'MaaControllerSetOption', flag, ptr, status, ptr, c.c_uint64)(controller, 3, c.byref(raw), 1)
        connection = bind(api, 'MaaControllerPostConnection', job, ptr)(controller)
        assert bind(api, 'MaaControllerWait', status, ptr, job)(controller, connection) == 3000
        tasker = create('MaaTasker')
        assert bind(api, 'MaaTaskerBindResource', flag, ptr, ptr)(tasker, resource)
        assert bind(api, 'MaaTaskerBindController', flag, ptr, ptr)(tasker, controller)
        task = bind(api, 'MaaTaskerPostTask', job, ptr, c.c_char_p, c.c_char_p)(tasker, b'DialogueOptions', b'{}')
        assert bind(api, 'MaaTaskerWait', status, ptr, job)(tasker, task) == 3000, 'OCR did not match'
        node, reco = job(), job()
        assert bind(api, 'MaaTaskerGetLatestNode', flag, ptr, c.c_char_p, ptr)(tasker, b'DialogueOptions', c.byref(node))
        assert bind(api, 'MaaTaskerGetNodeDetail', flag, ptr, job, ptr, ptr, ptr, ptr)(tasker, node.value, None, c.byref(reco), None, None)
        assert bind(api, 'MaaTaskerGetRecognitionDetail', flag, ptr, job, ptr, ptr, ptr, ptr, ptr, ptr)(
            tasker, reco.value, None, None, None, None, detail, None, None)
        return json.loads(bind(api, 'MaaStringBufferGet', c.c_char_p, ptr)(detail))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('runtime', type=Path)
    parser.add_argument('model_bundle', type=Path)
    parser.add_argument('image', type=Path)
    parser.add_argument('--roi', nargs=4, type=int, required=True, metavar=('X', 'Y', 'WIDTH', 'HEIGHT'))
    args = parser.parse_args()
    print(json.dumps(recognize(args.runtime.resolve(), args.model_bundle.resolve(), args.image.read_bytes(), args.roi), ensure_ascii=False))
