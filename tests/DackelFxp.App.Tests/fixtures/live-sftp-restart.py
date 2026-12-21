import base64
import hashlib
import json
import os
from pathlib import Path
import platform
import posixpath
import secrets
import socket
import stat
import subprocess
import sys
import tempfile
import threading

import paramiko


def run_restart_test(root):
    password = secrets.token_urlsafe(24)
    key = paramiko.ECDSAKey.generate()
    key_id = base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip("=")
    folders = {"/", "/start", "/start/nested"}

    class Login(paramiko.ServerInterface):
        def check_auth_password(self, username, supplied):
            if username == "dackel-fixture" and secrets.compare_digest(supplied, password):
                return paramiko.AUTH_SUCCESSFUL
            return paramiko.AUTH_FAILED

        def get_allowed_auths(self, username):
            return "password"

        def check_channel_request(self, kind, channel_id):
            return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    class Folders(paramiko.SFTPServerInterface):
        def canonicalize(self, path):
            return posixpath.normpath("/" + path.lstrip("/"))

        def stat(self, path):
            if self.canonicalize(path) not in folders:
                return paramiko.SFTP_NO_SUCH_FILE
            attrs = paramiko.SFTPAttributes()
            attrs.st_mode = stat.S_IFDIR | 0o755
            attrs.st_size = 0
            attrs.st_mtime = 0
            attrs.st_atime = 0
            return attrs

        lstat = stat

        def list_folder(self, path):
            path = self.canonicalize(path)
            if path not in folders:
                return paramiko.SFTP_NO_SUCH_FILE
            entries = []
            for child in folders.copy():
                if child != path and posixpath.dirname(child) == path:
                    attrs = self.stat(child)
                    attrs.filename = posixpath.basename(child)
                    entries.append(attrs)
            return entries

    def serve(listener):
        while True:
            try:
                client, _ = listener.accept()
            except OSError:
                return
            transport = paramiko.Transport(client)
            transport.add_server_key(key)
            transport.set_subsystem_handler("sftp", paramiko.SFTPServer, Folders)
            transport.start_server(server=Login())

    with socket.create_server(("127.0.0.1", 0)) as listener:
        threading.Thread(target=serve, daemon=True, args=(listener,)).start()
        setup = root / "fixture.json"
        setup.write_text(json.dumps({
            "profile": str(root / "profile"), "host": "127.0.0.1", "port": listener.getsockname()[1],
            "user": "dackel-fixture", "password": password, "hostKey": f"{key.get_name()} SHA256:{key_id}",
            "startFolder": "/start", "lastFolder": "/start/nested",
        }))
        for phase in ("record", "restore", "fallback"):
            if phase == "fallback":
                folders.remove("/start/nested")
            print(f"{platform.system()} SFTP restart phase: {phase}", flush=True)
            subprocess.run([*sys.argv[1:], "-class", "*LiveSftpRestartTests"], check=True, timeout=45,
                           env=dict(os.environ, DACKELFXP_LIVE_SFTP_SETUP=str(setup), DACKELFXP_LIVE_SFTP_PHASE=phase))


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit("Usage: python live-sftp-restart.py dotnet path/to/DackelFxp.App.Tests.dll")
    with tempfile.TemporaryDirectory(prefix="dackel-sftp-restart-") as root:
        run_restart_test(Path(root))
