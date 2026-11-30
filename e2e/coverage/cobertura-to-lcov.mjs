// Merge the e2e scenario Cobertura reports into one lcov file.
//
// Why: Sonar's C# Cobertura importer resolves report paths against the C#
// project (module) base dir, so the /src/... paths dotnet-coverage writes - and
// even repo-relative rewrites - match nothing and the API imports 0% coverage.
// The generic lcov sensor, on the other hand, resolves repo-relative SF: paths
// for any language (that's how ui.lcov lands), so the C# hits ride that channel.
//
// Usage: node cobertura-to-lcov.mjs <cobertura-dir> <out.lcov>
import { readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [dir, out] = process.argv.slice(2);
if (!dir || !out) {
  console.error('usage: cobertura-to-lcov.mjs <cobertura-dir> <out.lcov>');
  process.exit(2);
}

// dotnet-coverage stamps the API image's build dir (/src) into every filename;
// in this repo the sources sit under the project base dir with the same tail.
const toRepoPath = (filename) => filename.replace(/^\/+src\//, '').replace(/\\/g, '/');

const files = readdirSync(dir).filter((f) => f.endsWith('.cobertura.xml')).sort();
const parts = [];
let fileCount = 0;
let hitCount = 0;
for (const file of files) {
  const xml = readFileSync(join(dir, file), 'utf8');
  const classRe = /<class\b[^>]*filename="([^"]*)"([^>]*)>([\s\S]*?)<\/class>/g;
  let m;
  while ((m = classRe.exec(xml))) {
    const path = toRepoPath(m[1]);
    if (!path || path.startsWith('api/obj/')) continue; // generated regex sources
    const lines = [...m[3].matchAll(/<line number="(\d+)" hits="(\d+)"/g)];
    if (!lines.length) continue;
    // One SF block per class element: repeated records for the same file are
    // valid lcov and the sensor unions them (any hit counts as covered).
    const records = lines.map(([, number, hits]) => `DA:${number},${hits}`);
    hitCount += records.filter((r) => !r.endsWith(',0')).length;
    parts.push(['TN:', `SF:${path}`, ...records, 'end_of_record'].join('\n'));
    fileCount += 1;
  }
}
writeFileSync(out, parts.join('\n') + (parts.length ? '\n' : ''));
console.log(`cobertura-to-lcov: ${files.length} reports, ${fileCount} file records, ${hitCount} hit lines -> ${out}`);
