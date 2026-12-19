"""Exercise the mod's actual net48 pipe client against the bundled worker on Windows."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

studio = Path(__file__).resolve().parents[1]
game = Path(os.environ['ADOFAI_GAME_DIR'])
bundle = Path(sys.argv[1]).resolve()
with tempfile.TemporaryDirectory() as tmp:
    root = Path(tmp)
    shutil.copy(studio / 'mod/Worker.cs', root)
    shutil.copy(studio / 'tests/WorkerSmoke.cs', root)
    shutil.copy(game / 'A Dance of Fire and Ice_Data/Managed/Newtonsoft.Json.dll', root)
    (root / 'Smoke.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup><TargetFramework>net48</TargetFramework><LangVersion>latest</LangVersion>
        <OutputType>Exe</OutputType></PropertyGroup>
      <ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>Newtonsoft.Json.dll</HintPath></Reference></ItemGroup>
    </Project>''')
    subprocess.run(['dotnet', 'build', '--nologo'], cwd=root, check=True)
    subprocess.run([root / 'bin/Debug/net48/Smoke.exe', bundle], cwd=root, check=True,
                   env={**os.environ, 'PEV_STUDIO_HOME': str(root / '工程')}, timeout=30)
