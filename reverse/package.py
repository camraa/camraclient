"""python reverse/package.py <output folder>: camra-ida.zip, for "hcli plugin install" or a copy in the plugins folder of IDA."""
import os
import sys
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))


def ida(folder):
    files = {name: os.path.join("ida", name) for name in ("ida-plugin.json", "camra_plugin.py")}
    files.update({"camra_reverse/" + n: os.path.join("ida", "camra_reverse", n) for n in sorted(os.listdir(os.path.join(HERE, "ida", "camra_reverse"))) if n.endswith(".py")})
    files.update({"camra_reverse/shared/" + n: os.path.join("shared", n) for n in ("l10n.json", "prompt.txt")})
    path = os.path.join(folder, "camra-ida.zip")
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
        for name, source in files.items():
            with open(os.path.join(HERE, source), "rb") as f:
                z.writestr(zipfile.ZipInfo("camra/" + name), f.read(), zipfile.ZIP_DEFLATED)   # no date: same sources, same file
    return path


if __name__ == "__main__":
    os.makedirs(sys.argv[1], exist_ok=True)
    print(ida(sys.argv[1]))
