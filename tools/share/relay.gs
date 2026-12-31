// Receives match logs from GunGrid and mails them to the owner of this script. Setup: docs/SHARE_SETUP.md
// The web address of this script is public, so it accepts nothing but match logs, and only so many a day.
const DAILY_LIMIT = 60;          // a free Google account may send 100 mails a day
const MAX_REQUEST = 2000000;     // characters; a long match is about 100,000
const MAX_LOG = 10000000;        // characters after unpacking

function doGet() { return ContentService.createTextOutput('The GunGrid relay is running.'); }

function doPost(e) {
  try { return ContentService.createTextOutput(receive(e)); }
  catch (error) { console.error(error); return ContentService.createTextOutput('error'); }
}

function receive(e) {
  const text = e && e.postData && e.postData.contents;
  if (!text || text.length > MAX_REQUEST) return 'refused: size';
  let m;
  try { m = JSON.parse(text); } catch (error) { return 'refused: format'; }
  if (m.format !== 'gungrid-log-1' || !/^\d{4}-\d\d-\d\d-\d{6}-\d{1,20}$/.test(m.name) || typeof m.summary !== 'string' || typeof m.log !== 'string') return 'refused: format';
  if (!m.summary.startsWith('# GunGrid match') || m.summary.length > 50000) return 'refused: summary';
  const packed = Utilities.newBlob(Utilities.base64Decode(m.log), 'application/x-gzip', m.name + '.jsonl.gz');
  const log = Utilities.ungzip(packed).getDataAsString();
  if (log.length > MAX_LOG || !log.startsWith('{"seed":')) return 'refused: log';

  const lock = LockService.getScriptLock();
  lock.waitLock(20000);
  try {
    // In multiplayer several players may share the same match. One mail is enough.
    const cache = CacheService.getScriptCache();
    const mark = Utilities.base64Encode(Utilities.computeDigest(Utilities.DigestAlgorithm.MD5, log));
    if (cache.get(mark)) return 'ok';
    const store = PropertiesService.getScriptProperties();
    const today = new Date().toISOString().slice(0, 10);
    const count = store.getProperty('day') === today ? Number(store.getProperty('count')) : 0;
    if (count >= DAILY_LIMIT) return 'full';
    const title = m.summary.split('\n')[0].slice(2, 150);
    MailApp.sendEmail({
      to: Session.getEffectiveUser().getEmail(),
      subject: title,
      body: m.summary,
      attachments: [packed, Utilities.newBlob(m.summary, 'text/markdown', m.name + '.md')],
    });
    store.setProperties({ day: today, count: String(count + 1) });
    cache.put(mark, '1', 21600);
    return 'ok';
  } finally { lock.releaseLock(); }
}
