"""Run by the container entrypoint inside runsc. Stdout transports a single stored ZIP or, with exit code 3, what is wrong."""
import os
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

signal.alarm(205)
output = Path("/output")
with tempfile.TemporaryFile() as reason:
    if subprocess.run([sys.executable, "-I", "/opt/ayrport/tools/build/run.py", sys.argv[1], "/input", str(output)],
                      stdout=subprocess.DEVNULL, stderr=reason, timeout=195, check=False).returncode:
        reason.seek(0)
        sys.stdout.buffer.write(reason.read(4096))
        sys.stdout.flush()
        os._exit(3)
with tempfile.TemporaryFile() as stream:
    count = 0
    with zipfile.ZipFile(stream, "w", allowZip64=False) as archive:
        for folder, directories, names in os.walk(output):
            for name in sorted(names):
                file = Path(folder) / name
                meta = file.lstat()
                count += 1
                if count > 1000 or not stat.S_ISREG(meta.st_mode) or meta.st_nlink != 1:
                    sys.exit(1)
                archive.write(file, file.relative_to(output).as_posix())
    stream.seek(0)
    shutil.copyfileobj(stream, sys.stdout.buffer)
