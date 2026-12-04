"""Compile caller-supplied source and exercise exact bundled Rough Seas IL with Harmony."""
import argparse
import os
from pathlib import Path
import subprocess
from xml.sax.saxutils import escape

p = argparse.ArgumentParser()
p.add_argument('--game', required=True, type=Path)
p.add_argument('--rough-seas', required=True, type=Path)
p.add_argument('--legacy-compat', required=True, type=Path)
p.add_argument('--source', type=Path, default=Path(__file__).resolve().parents[1] / 'src')
p.add_argument('--dotnet', required=True, type=Path)
p.add_argument('--output', required=True, type=Path)
a = p.parse_args()
a.output.mkdir(parents=True, exist_ok=True)
root = Path(__file__).resolve().parent
refs = list(a.game.glob('*.dll')) + list((a.game / 'Lib').glob('*.dll')) + list((a.game / 'Mods').glob('*.dll'))
refs += [a.rough_seas, a.legacy_compat]
refxml = ''.join(f'<Reference Include="{escape(x.stem)}"><HintPath>{escape(str(x.resolve()))}</HintPath></Reference>' for x in refs)
sources = [root / 'StartupChecks.cs', root / 'RowingProgram.cs'] + sorted(a.source.glob('*.cs'))
compilexml = ''.join(f'<Compile Include="{escape(str(x.resolve()))}"/>' for x in sources)
project = a.output / 'Startup.csproj'
project.write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems><Nullable>disable</Nullable></PropertyGroup><ItemGroup>{compilexml}{refxml}</ItemGroup></Project>')
env = dict(os.environ, DOTNET_ROOT=str(a.dotnet.resolve().parent))
# A distinct source assembly identity models the game's separately compiled source contexts.
reload_dir = a.output / 'reload'
reload_dir.mkdir(exist_ok=True)
reload_sources = ''.join(f'<Compile Include="{escape(str(x.resolve()))}"/>' for x in sorted(a.source.glob('*.cs')))
reload_project = reload_dir / 'QuietRoughSeas.Reload.csproj'
reload_project.write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems><Nullable>disable</Nullable></PropertyGroup><ItemGroup>{reload_sources}{refxml}</ItemGroup></Project>')
subprocess.run([str(a.dotnet), 'build', str(reload_project), '-c', 'Release'], env=env, check=True)
reload_dll = reload_dir / 'bin/Release/net10.0/QuietRoughSeas.Reload.dll'
subprocess.run([str(a.dotnet), 'run', '--project', str(project), '-c', 'Release', '--', str(a.rough_seas.resolve()), str(a.legacy_compat.resolve()), str(reload_dll.resolve())], env=env, check=True)
