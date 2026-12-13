# S3 Sync

Syncs your board between devices through a bucket you own, on any S3-compatible service:
Cloudflare R2, Backblaze B2, MinIO, AWS S3, Wasabi, and others. There is no server of ours.
Everything is encrypted with your passphrase before it leaves the device, so the provider sees
only ciphertext and object names.

It's a sample for people writing connectors: one Python file with no packages (Python 3.9 or
newer). It uses secrets, Test Connection, the change feed with a saved place, `apply`, device ids,
and encryption on the device.

## What it does

Every minute, on each device:

1. **Sends** what was changed on this device since last time (`openboard changes --connector s3`),
   as one encrypted object, then saves its place in the feed.
2. **Receives** what the other devices sent since last time, oldest first, and applies it
   (`openboard apply`). For each field the newest edit wins; the other edits are kept in History.
3. Updates its entry in `devices/`, so Test Connection can name the other devices.

The first time a device syncs, it also sends its whole board once (its **base**). A device that
joins later starts from the bases, then the changes. The base carries the oldest possible clock, so
any real edit wins over it, and work items from before your board kept a change feed come along too.

What the bucket holds, under the folder setting (`openboard/` by default). Each device writes only
its own objects, so nothing needs a lock:

```
openboard/
  devices/<device>.json                       name and last seen (no board data)
  base/<device>.jsonl.enc                     the board when the device joined, sent once
  changes/<device>/<first>-<last>.jsonl.enc   its changes, numbered by the device's feed
```

What doesn't sync: app settings, repository paths, claim keys, and each connector's settings
and secrets. These stay on each device.

## Set it up

You need a bucket and an access key that can read and write it:

| Service | Endpoint | Region |
|---|---|---|
| Cloudflare R2 | `https://<account id>.r2.cloudflarestorage.com` (R2 › API › Manage API tokens, "Object Read & Write") | `auto` |
| Backblaze B2 | `https://s3.<region>.backblazeb2.com` (an application key for the bucket) | e.g. `us-west-004` |
| AWS S3 | `https://s3.<region>.amazonaws.com` | e.g. `us-east-1` |
| MinIO | `http://<host>:9000` | `us-east-1` |

On each device, use the same bucket, folder, and passphrase:

```bash
openboard connector add samples/connector/s3 --yes
openboard connector set s3 endpoint https://<account id>.r2.cloudflarestorage.com
openboard connector set s3 bucket my-boards
echo -n 'ACCESS KEY ID' | openboard connector set s3 access_key
echo -n 'SECRET ACCESS KEY' | openboard connector set s3 secret_key
echo -n 'a long passphrase' | openboard connector set s3 passphrase
openboard connector run s3 --check      # "Connected to my-boards: no other devices yet."
openboard connector run s3              # sync once
openboard connector enable s3           # then every minute, while the app (or `serve`) runs
```

The keys and the passphrase go to the Keychain (Secret Service or a private file on Linux).
Typed after `echo`, they stay in your shell history. To keep them out of it, run
`openboard connector set s3 passphrase` alone, type the value, and press Ctrl-D.

The passphrase can't be recovered. Without it, the bucket's contents can't be read; to start over,
empty the folder in the bucket and set a new passphrase on every device.

## Good to know

- **Encryption.** The standard library has no AEAD cipher, so the sample uses HMAC-SHA256 twice:
  in counter mode as the keystream, and over the object's name, nonce, and ciphertext to
  authenticate it (encrypt-then-MAC). Keys come from the passphrase through PBKDF2-SHA256 with
  600,000 rounds, salted with the bucket and folder. Each object starts with `OBS1`, so a
  connector built on it can move to XChaCha20-Poly1305 or [age](https://age-encryption.org) and
  still read old objects. For anything beyond a sample, use one of those.
- **Two devices editing at once** is fine: edits to different fields both stay, and for the same
  field the later one wins on every device. Work item numbers that clash are renumbered.
- **The bucket only grows.** Old change objects are never deleted. A board's changes are small (a
  few KB a day), but a later version could write fresh bases and drop the changes they cover.
- **Lost a device?** Its objects stay and do no harm. Delete `base/<device>.jsonl.enc`,
  `changes/<device>/`, and `devices/<device>.json` to forget it.
- **Logs.** `openboard connector log s3` shows what each run sent and received, and any change
  another device sent that this one refused (with the reason).

## Test

`test.py` runs three devices against a small S3 server of its own, which checks every request's
signature. It also checks the signing against AWS's published examples. No bucket or network is
needed:

```bash
(cd core && cargo build) && python3 samples/connector/s3/test.py
```
