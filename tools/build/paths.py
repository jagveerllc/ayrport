# SPDX-License-Identifier: Apache-2.0
"""What a file of a project may be called. The builders and their gateway both check it."""
import re

NAME = re.compile(r'[^. <>:"/\\|?*#%\x00-\x1f\x7f-\x9f\u2028-\u202e\u2066-\u2069]'
                  r'(?:[^<>:"/\\|?*#%\x00-\x1f\x7f-\x9f\u2028-\u202e\u2066-\u2069]*'
                  r'[^. <>:"/\\|?*#%\x00-\x1f\x7f-\x9f\u2028-\u202e\u2066-\u2069])?')
# Caches, keys, source maps, and what Windows can't have.
REFUSED = re.compile(
    r"node_modules|__pycache__|__macosx|thumbs\.db|export_credentials\.cfg|id_(?:rsa|ed25519|ecdsa)"
    r"|.*\.(?:pem|key|p12|pfx|kdbx|jks|keystore|sqlite3?|tfstate|(?:js|mjs|css)\.map)"
    r"|(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\..*)?", re.I)
# Words that name credentials, in files that hold text. Artwork, sound and levels may use them freely.
CREDENTIALS = re.compile(
    r"(?:^|[-_.])(?:creds|credentials?|secrets?|service[-_]?account|private[-_]?key|env)(?:[-_.]|$)", re.I)
TEXT = re.compile(r"^[^.]*$|\.(?:json|txt|ya?ml|ini|env)$", re.I)


class Refused(Exception):
    """What is wrong, for a person. Never has a file's content or what a tool wrote."""


def check_name(path):
    """`path` is relative, with forward slashes."""
    parts = path.split("/")
    # Godot leaves a folder with a .gdignore alone. No other name may begin with a dot.
    if parts[-1] == ".gdignore":
        parts[-1] = "gdignore"
    if (len(path) > 240 or any(not NAME.fullmatch(part) or REFUSED.fullmatch(part) for part in parts)
            or TEXT.search(parts[-1]) and CREDENTIALS.search(parts[-1])):
        raise Refused("A file has a name that isn't portable, or is private: a cache, a key or a source map.")
