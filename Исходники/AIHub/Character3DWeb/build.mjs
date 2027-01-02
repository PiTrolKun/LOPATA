// Rebuild using npm ci and npm run build, or an existing pinned dependency directory.
import {createRequire} from 'node:module';
import {fileURLToPath} from 'node:url';
import {resolve} from 'node:path';
const cwd=fileURLToPath(new URL('.',import.meta.url));
const dir=resolve(process.argv[2]||cwd);
const require=createRequire(resolve(dir,'package.json'));
const esbuild=require('esbuild');
if(esbuild.version!=='0.25.12'||require('./node_modules/three/package.json').version!=='0.180.0')throw Error('Use the pinned package-lock');
await esbuild.build({absWorkingDir:cwd,entryPoints:['editor.mjs'],bundle:true,minify:true,legalComments:'inline',outfile:'editor.js',target:'chrome113',nodePaths:[resolve(dir,'node_modules')]});
