# Receiving shared play data

Players can turn on *Settings > Play data > Share play data*. The game then sends each match log to a small script in your Google account, and the script mails it to you. No password or mail address is in the game. Until you do this, the switch is greyed out.

## Set it up once (about 10 minutes)
1. Open <https://script.google.com> with the account that should get the mails and choose **New project**. Name it "GunGrid relay".
2. Delete what is in the editor, paste all of [`tools/share/relay.gs`](../tools/share/relay.gs) and save.
3. Choose **Deploy > New deployment**, click the gear and pick **Web app**. Set *Execute as* to **Me** and *Who has access* to **Anyone**. Press **Deploy**.
4. Google asks for permission to send mail as you and warns that it has not checked the app. It is your own script: choose *Advanced > Go to GunGrid relay*, then *Allow*.
5. Copy the **Web app URL** (it ends in `/exec`). Opened in a browser it must say "The GunGrid relay is running."
6. Put it into `game/src/ShareAddress.cs` between the quotes, raise the version and make a release. Older versions cannot share.

To check it: turn sharing on, play against the AI for at least 30 seconds and leave the match. The mail comes within a minute; look in the spam folder too.

## Good to know
- The address is public, as the game contains it. The script therefore takes only match logs, at most 2 MB each and 60 a day. If someone abuses it anyway, choose *Deploy > Manage deployments > Archive*: sharing stops at once.
- When several players share the same match, you get one mail.
- The mail text is the summary. The attached `.jsonl.gz` unpacks to the file that `GunGrid.Headless replay` reads.
- After changing the script: *Manage deployments > Edit > New version*. A new deployment would get another address.
- Tests: `python tools/share/test.py` (the game's side) and `node tools/share/relay.test.mjs` (the script).
