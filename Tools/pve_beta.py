"""Prepare and exercise the Linux x64 closed beta after Hybrid ACZ packaging."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import tomllib
from urllib.request import urlopen
from zipfile import ZIP_DEFLATED, ZipFile

ENGINE = '298.0.8'
PIN = '28343ae5570005f80e29de875f5e2e06ae3d16f9'


def check_engine():
    actual = subprocess.check_output(['git', '-C', 'RobustToolbox', 'rev-parse', 'HEAD'], text=True).strip()
    if actual != PIN:
        sys.exit('Review the engine security release and update the beta pin before packaging')
    with urlopen('https://robust-builds.cdn.spacestation14.com/manifest.json', timeout=30) as reply:
        build = json.load(reply)[ENGINE]
    if build.get('insecure') or build.get('redirect') or not build['platforms']:
        sys.exit('Engine revoked or superseded by Space Wizards; review the new release')
    print('Approved engine:', ENGINE, actual)


def configure():
    profile = Path('pve.toml').read_text().split('[net]', 1)[1]
    profile = '[net]' + profile.replace('bindto = "127.0.0.1"', 'bindto = "0.0.0.0"\nport = 1212')
    profile = profile.replace('[status]\nenabled = false', '[status]\nenabled = true')
    profile = profile.replace('[game]', '[game]\nhostname = "RMC PvE | Closed Beta"')
    profile += f'''
[auth]
mode = 1
allowlocal = false

[console]
loginlocal = false

[whitelist]
enabled = true
prototype_list = "basicWhitelist"

[build]
engine_version = "{ENGINE}"
fork_id = "rmc-pve-beta"
'''
    config = tomllib.loads(profile)
    assert config['net']['bindto'] == '0.0.0.0' and not config['hub']['advertise']
    assert config['game']['defaultpreset'] == 'RMCPvE' and config['status']['enabled']
    return profile


def smoke(folder):
    with subprocess.Popen(['dotnet', 'Robust.Server.dll'], cwd=folder, stdin=subprocess.PIPE) as server:
        try:
            for _ in range(120):
                if server.poll() is not None:
                    sys.exit(f'Packaged server exited early: {server.returncode}')
                try:
                    with urlopen('http://127.0.0.1:1212/status', timeout=3) as reply:
                        status = json.load(reply)
                    if status.get('preset') == 'RMC PvE':
                        break
                except OSError:
                    pass
                time.sleep(1)
            else:
                sys.exit('PvE lobby did not start')
            print('Lobby:', status)
            assert status['soft_max_players'] == 40
            with urlopen('http://127.0.0.1:1212/info', timeout=90) as reply:
                info = json.load(reply)
            assert info['auth']['mode'] == 'Required' and info['auth']['public_key']
            build = info['build']
            assert build['engine_version'] == ENGINE and build['fork_id'] == 'rmc-pve-beta'
            assert build['acz'] and build['manifest_hash']
            with urlopen('http://127.0.0.1:1212/manifest.txt', timeout=30) as reply:
                assert b'Content.Client.dll' in reply.read()
            print('Launcher: required auth, engine', ENGINE, 'and client manifest OK')
        finally:
            server.terminate()
            server.wait(timeout=30)


if __name__ == '__main__':
    check_engine()
    if sys.argv[1:] == ['--check']:
        sys.exit(0)
    target = Path('release/RMC-PvE-beta-linux-x64.zip')
    with ZipFile('release/SS14.Server_linux-x64.zip') as archive, tempfile.TemporaryDirectory() as tmp:
        folder = Path(tmp)
        archive.extractall(folder)
        # Bound young-generation pauses while large colonies are being populated.
        runtime = folder / 'Robust.Server.runtimeconfig.json'
        settings = json.loads(runtime.read_text(encoding='utf-8-sig'))
        options = settings['runtimeOptions']['configProperties']
        assert options['System.GC.Server'] is True
        options['System.GC.Gen0MaxBudget'] = 16 * 1024 * 1024
        runtime.write_text(json.dumps(settings, indent=2) + '\n')
        (folder / 'server_config.toml').write_text(configure())
        shutil.copy('PVE_BETA.md', folder)
        # Package before boot: never distribute smoke-test databases or credentials.
        with ZipFile(target, 'w', compression=ZIP_DEFLATED, compresslevel=1) as package:
            for file in folder.rglob('*'):
                if file.is_file():
                    package.write(file, file.relative_to(folder))
        with ZipFile(target) as packed:
            assert json.loads(packed.read(runtime.name)) == settings
            print('PvE Server GC: Gen0MaxBudget =', options['System.GC.Gen0MaxBudget'])
        smoke(folder)
