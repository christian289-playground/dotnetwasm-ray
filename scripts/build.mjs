import { execFileSync } from 'node:child_process';
import { renameSync, rmSync } from 'node:fs';

function publish(name, destination, ...properties) {
  const output = `artifacts/${name}/publish-site`;
  rmSync(output, { recursive: true, force: true });
  // AOT strips method bodies. Reusing its obj tree breaks the next interpreter build.
  execFileSync('dotnet', ['publish', 'src', '-c', 'Release', '--artifacts-path', `artifacts/${name}`,
    '-o', output, '-v:q', ...properties], { stdio: 'inherit' });
  rmSync(destination, { recursive: true, force: true });
  renameSync(`${output}/wwwroot`, destination);
}

publish('interpreter', 'artifacts/site');
publish('aot', 'artifacts/site/aot', '-p:RunAOTCompilation=true', '-p:WasmBuildNative=true');
