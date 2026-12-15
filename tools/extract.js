const fs = require('fs');
module.exports = (file) => {
  const src = fs.readFileSync(file, 'utf8');
  const m = src.match(/public const string Html = """\r?\n([\s\S]*?)\r?\n""";/);
  if (!m) throw new Error('Html raw string not found in ' + file);
  return m[1];
};
