"""Start the reference editor on loopback for cross-editor checks."""
import importlib.util
import os
from pathlib import Path
import sys
import threading

root = Path(__file__).resolve().parent
native = root/'native'
for key in list(os.environ):
    if key.startswith('EON_'):
        del os.environ[key]
for key, name in {'MULTISCALE_COMPILER':'multiscale_graph.py', 'MULTISCALE_EXE':'eon-multiscale.exe',
                  'OPT_CALIBRATION':'calibration.py', 'OPT_DESIGN_CLI':'eonopt_cli.exe'}.items():
    os.environ['EON_'+key] = str(native/name)
os.environ['EON_MULTISCALE_PYTHON'] = sys.executable
spec = importlib.util.spec_from_file_location('workbench', root/'gui/server.py')
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)
adapter = importlib.util.spec_from_file_location('research', root/'research.py')
server.research = importlib.util.module_from_spec(adapter)
adapter.loader.exec_module(server.research)
waves = importlib.util.spec_from_file_location('waves', root/'waves.py')
server.waves = importlib.util.module_from_spec(waves)
waves.loader.exec_module(server.waves)
for file in sorted((root/'examples/verified/vascular').glob('*.yaml')):
    server.EXAMPLES[file.stem] = file


def serve():
    # Fresh Chromium sessions load many ES modules over separate HTTP/1.0
    # connections. Set the listen backlog before bind_server activates the socket.
    server.ModelServer.request_queue_size = 64
    with server.bind_server(0, native/'eon-cardio0d.exe', native/'eon-transient.exe') as app:
        def watch():
            sys.stdin.buffer.read(1)  # EOF also stops a server orphaned by a desktop crash.
            app.shutdown()
        threading.Thread(target=watch, daemon=True).start()
        print(app.server_port, flush=True)
        app.serve_forever(poll_interval=0.15)


if __name__ == '__main__':
    serve()
