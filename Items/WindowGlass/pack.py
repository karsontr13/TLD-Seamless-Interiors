# Zips Items/WindowGlass/pack and the Unity Addressables output into SeamlessInteriorsWindowGlass.modcomponent.
import os, zipfile

PROJECT = r"D:\UnityProjeler\TLD_SIWindowGlass"
here = os.path.dirname(os.path.abspath(__file__)); pack = os.path.join(here, "pack")
BUILD = os.path.join(PROJECT, "ServerData", "StandaloneWindows64")
BUILTIN = os.path.join(PROJECT, "Library", "com.unity.addressables", "aa", "Windows", "StandaloneWindows64")
assert os.path.isfile(os.path.join(BUILD, "catalog_siwindowglass.json")), "catalog missing: run the Unity build first"

# The definitions without a byte-order mark, which the JSON reader may not take.
for root, _, files in os.walk(pack):
    for name in files:
        path = os.path.join(root, name)
        data = open(path, "rb").read()
        if data.startswith(b"\xef\xbb\xbf"): open(path, "wb").write(data[3:])

with zipfile.ZipFile(os.path.join(here, "SeamlessInteriorsWindowGlass.modcomponent"), "w", zipfile.ZIP_DEFLATED) as archive:
    for root, _, files in os.walk(pack):
        for name in files:
            relative = os.path.relpath(os.path.join(root, name), pack).replace(os.sep, "/")
            archive.write(os.path.join(root, name), relative); print(relative)
    for folder, only in ((BUILD, ""), (BUILTIN, ".bundle")):
        for name in sorted(os.listdir(folder)):
            if name.endswith(only): archive.write(os.path.join(folder, name), "bundle/" + name); print("bundle/" + name)
