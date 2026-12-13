//! Connector secrets (tokens, passwords), kept outside the store: the Keychain on a Mac, Credential
//! Manager on Windows, Secret Service on Linux. Every connector's secrets share one item there,
//! "OpenBoard connectors", holding a JSON map of `connector/account` to value, so the system asks
//! for access once, not once per field. Each change reads, edits, and writes that item back under a
//! lock file beside it (`.secrets.lock`), so two processes (the app, the command, `connector
//! serve`) can't lose each other's writes; the write itself replaces the item at once.
//!
//! A file only its owner can read, `secrets.json` (the same map), takes the item's place when
//! `OPENBOARD_SECRETS=file` says so (tests, headless use), and on Linux when there is no Secret
//! Service at all (a server with no D-Bus session or no keyring daemon). A keyring that is there
//! but locked, or an unlock prompt that was dismissed, is an error: the secret never lands in the
//! file for that.
//!
//! Older versions kept one item per secret ("OpenBoard connector <id>"); a read that misses a
//! secret looks there, moves what it finds into the shared item, and deletes the old one.

use std::collections::BTreeMap;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use crate::error::CoreError;

const SERVICE: &str = "OpenBoard connectors";
const ACCOUNT: &str = "secrets";

/// Where the shared item lives: the system's password store, or a stand-in in tests.
pub trait Vault: Send + Sync {
    /// The shared item's contents, or `None` when there is none yet.
    fn read(&self) -> keyring::Result<Option<Vec<u8>>>;
    /// Replaces the shared item's contents in one write.
    fn write(&self, contents: &[u8]) -> keyring::Result<()>;
    fn clear(&self) -> keyring::Result<()>;
    /// A secret an older version kept in an item of its own.
    fn legacy_get(&self, connector: &str, account: &str) -> keyring::Result<Option<String>>;
    fn legacy_delete(&self, connector: &str, account: &str) -> keyring::Result<()>;
}

/// The system's password store, through `keyring`.
struct SystemVault;

impl Vault for SystemVault {
    fn read(&self) -> keyring::Result<Option<Vec<u8>>> {
        match keyring::Entry::new(SERVICE, ACCOUNT)?.get_secret() {
            Ok(contents) => Ok(Some(contents)),
            Err(keyring::Error::NoEntry) => Ok(None),
            Err(error) => Err(error),
        }
    }

    fn write(&self, contents: &[u8]) -> keyring::Result<()> {
        keyring::Entry::new(SERVICE, ACCOUNT)?.set_secret(contents)
    }

    fn clear(&self) -> keyring::Result<()> {
        match keyring::Entry::new(SERVICE, ACCOUNT)?.delete_credential() {
            Ok(()) | Err(keyring::Error::NoEntry) => Ok(()),
            Err(error) => Err(error),
        }
    }

    fn legacy_get(&self, connector: &str, account: &str) -> keyring::Result<Option<String>> {
        match legacy_entry(connector, account)?.get_password() {
            Ok(value) => Ok(Some(value)),
            Err(keyring::Error::NoEntry) => Ok(None),
            Err(error) => Err(error),
        }
    }

    fn legacy_delete(&self, connector: &str, account: &str) -> keyring::Result<()> {
        match legacy_entry(connector, account)?.delete_credential() {
            Ok(()) | Err(keyring::Error::NoEntry) => Ok(()),
            Err(error) => Err(error),
        }
    }
}

fn legacy_entry(connector: &str, account: &str) -> keyring::Result<keyring::Entry> {
    keyring::Entry::new(&format!("OpenBoard connector {connector}"), account)
}

#[derive(Clone)]
pub enum Secrets {
    /// The shared item in `vault`; `fallback` is the file used on Linux without Secret Service.
    System {
        vault: Arc<dyn Vault>,
        fallback: PathBuf,
    },
    File(PathBuf),
}

impl std::fmt::Debug for Secrets {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Secrets::System { fallback, .. } => f.debug_struct("System").field("fallback", fallback).finish(),
            Secrets::File(path) => f.debug_tuple("File").field(path).finish(),
        }
    }
}

impl Secrets {
    /// The store for connectors kept in `root`; the file, when used, is `root/secrets.json`.
    pub fn for_root(root: &Path) -> Secrets {
        let file = root.join("secrets.json");
        match std::env::var("OPENBOARD_SECRETS").as_deref() {
            Ok("file") => Secrets::File(file),
            _ => Secrets::System { vault: Arc::new(SystemVault), fallback: file },
        }
    }

    pub fn set(&self, connector: &str, account: &str, value: &str) -> Result<(), CoreError> {
        self.update(|secrets| {
            secrets.insert(key(connector, account), value.to_string());
        })?;
        // An older copy in an item of its own goes, so it can't come back.
        self.forget_legacy(connector, &[account.to_string()])
    }

    pub fn get(&self, connector: &str, account: &str) -> Result<Option<String>, CoreError> {
        Ok(self.get_many(connector, &[account.to_string()])?.remove(account))
    }

    /// The values of `accounts` that are saved, by account, read from the shared item once.
    pub fn get_many(&self, connector: &str, accounts: &[String]) -> Result<BTreeMap<String, String>, CoreError> {
        let mut stored = self.read_all()?;
        let mut found: BTreeMap<String, String> = accounts
            .iter()
            .filter_map(|account| stored.remove(&key(connector, account)).map(|value| (account.clone(), value)))
            .collect();
        let Secrets::System { vault, .. } = self else { return Ok(found) };
        // Saved by an older version, one item per secret: move them into the shared item.
        let mut moved = BTreeMap::new();
        for account in accounts.iter().filter(|account| !found.contains_key(*account)) {
            match vault.legacy_get(connector, account) {
                Ok(Some(value)) => {
                    moved.insert(account.clone(), value);
                }
                Ok(None) => {}
                Err(error) if no_password_store(&error) => {}
                Err(error) => return Err(failed(error)),
            }
        }
        if !moved.is_empty() {
            self.update(|secrets| {
                for (account, value) in &moved {
                    secrets.entry(key(connector, account)).or_insert_with(|| value.clone());
                }
            })?;
            for account in moved.keys() {
                // Left behind if it can't go; the shared item is read first from now on.
                let _ = vault.legacy_delete(connector, account);
            }
            found.extend(moved);
        }
        Ok(found)
    }

    pub fn delete(&self, connector: &str, account: &str) -> Result<(), CoreError> {
        self.delete_many(connector, &[account.to_string()])
    }

    /// Removes several of a connector's secrets in one write.
    pub fn delete_many(&self, connector: &str, accounts: &[String]) -> Result<(), CoreError> {
        if accounts.is_empty() {
            return Ok(());
        }
        self.update(|secrets| {
            for account in accounts {
                secrets.remove(&key(connector, account));
            }
        })?;
        self.forget_legacy(connector, accounts)
    }

    /// The fallback file, when the system's password store was missing and it holds secrets of
    /// `connector`. `None` when they are all in the system's store, or the file was asked for.
    pub fn fallback_holding(&self, connector: &str) -> Option<PathBuf> {
        let Secrets::System { fallback, .. } = self else { return None };
        let prefix = format!("{connector}/");
        let secrets = file_read(fallback).ok()?;
        secrets.keys().any(|key| key.starts_with(&prefix)).then(|| fallback.clone())
    }

    /// Reads every secret, changes them with `change`, and writes them back, holding the lock
    /// from the read to the write so no other process writes in between.
    fn update(&self, change: impl FnOnce(&mut BTreeMap<String, String>)) -> Result<(), CoreError> {
        let _lock = self.lock()?;
        let mut secrets = self.read_all()?;
        let before = secrets.clone();
        change(&mut secrets);
        let leftover = matches!(self, Secrets::System { fallback, .. } if fallback.exists());
        if secrets != before || leftover { self.write_all(&secrets) } else { Ok(()) }
    }

    /// Every connector's secrets. No lock is needed to read: a write replaces the whole item.
    fn read_all(&self) -> Result<BTreeMap<String, String>, CoreError> {
        match self {
            Secrets::File(path) => file_read(path),
            Secrets::System { vault, fallback } => {
                let mut secrets = match vault.read() {
                    Ok(Some(contents)) => serde_json::from_slice(&contents).map_err(|_| CoreError::Storage {
                        message: format!("The \"{SERVICE}\" item in the system's password store isn't readable."),
                    })?,
                    Ok(None) => BTreeMap::new(),
                    Err(error) if no_password_store(&error) => return file_read(fallback),
                    Err(error) => return Err(failed(error)),
                };
                // Kept in the file while there was no keyring; the next write moves them over.
                if fallback.exists() {
                    for (key, value) in file_read(fallback)? {
                        secrets.entry(key).or_insert(value);
                    }
                }
                Ok(secrets)
            }
        }
    }

    fn write_all(&self, secrets: &BTreeMap<String, String>) -> Result<(), CoreError> {
        match self {
            Secrets::File(path) => file_write(path, secrets),
            Secrets::System { vault, fallback } => {
                let written = if secrets.is_empty() {
                    vault.clear()
                } else {
                    // Compact: Credential Manager holds at most 2,560 bytes.
                    vault.write(serde_json::to_string(secrets).unwrap_or_default().as_bytes())
                };
                match written {
                    Ok(()) => {
                        if fallback.exists() {
                            std::fs::remove_file(fallback)?;
                        }
                        Ok(())
                    }
                    Err(error) if no_password_store(&error) => file_write(fallback, secrets),
                    Err(keyring::Error::TooLong(_, limit)) => Err(CoreError::invalid(format!(
                        "The connectors' secrets together are longer than the system's password store \
                         takes ({limit} bytes). Remove a connector you don't use, or shorten a secret."
                    ))),
                    Err(error) => Err(failed(error)),
                }
            }
        }
    }

    fn forget_legacy(&self, connector: &str, accounts: &[String]) -> Result<(), CoreError> {
        let Secrets::System { vault, .. } = self else { return Ok(()) };
        for account in accounts {
            match vault.legacy_delete(connector, account) {
                Ok(()) => {}
                Err(error) if no_password_store(&error) => {}
                Err(error) => return Err(failed(error)),
            }
        }
        Ok(())
    }

    /// Taken for each change; let go when the file closes, so a crash can't leave it held.
    fn lock(&self) -> Result<std::fs::File, CoreError> {
        let path = match self {
            Secrets::File(path) | Secrets::System { fallback: path, .. } => path.with_file_name(".secrets.lock"),
        };
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent)?;
        }
        let file = std::fs::OpenOptions::new().create(true).truncate(false).write(true).open(&path)?;
        file.lock()?;
        Ok(file)
    }
}

/// Whether the system's password store failed because there is none: no D-Bus session, or no
/// Secret Service on it. Only Linux has a fallback; a Keychain or Credential Manager failure is
/// always an error, and so is a locked keyring or a dismissed prompt (`NoStorageAccess`).
fn no_password_store(error: &keyring::Error) -> bool {
    cfg!(target_os = "linux")
        && matches!(error, keyring::Error::PlatformFailure(inner) if names_no_service(&format!("{inner:?}")))
}

/// The D-Bus errors that say there is no session bus or no Secret Service on it.
fn names_no_service(text: &str) -> bool {
    const MISSING: [&str; 6] = [
        "org.freedesktop.DBus.Error.ServiceUnknown",
        "org.freedesktop.DBus.Error.NameHasNoOwner",
        "org.freedesktop.DBus.Error.NoServer",
        "org.freedesktop.DBus.Error.FileNotFound",
        "org.freedesktop.DBus.Error.NotSupported",
        "org.freedesktop.DBus.Error.Spawn.",
    ];
    text.contains("Unavailable") || MISSING.iter().any(|name| text.contains(name))
}

fn failed(error: keyring::Error) -> CoreError {
    CoreError::Storage { message: format!("The system's password store refused: {error}") }
}

fn key(connector: &str, account: &str) -> String {
    format!("{connector}/{account}")
}

fn file_read(path: &Path) -> Result<BTreeMap<String, String>, CoreError> {
    match std::fs::read_to_string(path) {
        Ok(text) => serde_json::from_str(&text)
            .map_err(|_| CoreError::Storage { message: format!("{} isn't a secrets file.", path.display()) }),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(BTreeMap::new()),
        Err(error) => Err(error.into()),
    }
}

fn file_write(path: &Path, secrets: &BTreeMap<String, String>) -> Result<(), CoreError> {
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent)?;
    }
    let text = serde_json::to_string_pretty(secrets).unwrap_or_default();
    // Written to a new file that only its owner can read, then moved over the old one.
    let temporary = path.with_extension("json.new");
    let mut options = std::fs::OpenOptions::new();
    options.write(true).create(true).truncate(true);
    #[cfg(unix)]
    std::os::unix::fs::OpenOptionsExt::mode(&mut options, 0o600);
    std::io::Write::write_all(&mut options.open(&temporary)?, text.as_bytes())?;
    std::fs::rename(&temporary, path)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::Mutex;

    /// A password store in memory, with a way to make it fail.
    #[derive(Default)]
    struct FakeVault {
        item: Mutex<Option<Vec<u8>>>,
        legacy: Mutex<BTreeMap<String, String>>,
        writes: Mutex<usize>,
        failure: Mutex<Option<fn() -> keyring::Error>>,
    }

    impl FakeVault {
        fn fail(&self) -> keyring::Result<()> {
            match *self.failure.lock().unwrap() {
                Some(make) => Err(make()),
                None => Ok(()),
            }
        }

        fn stored(&self) -> BTreeMap<String, String> {
            self.item.lock().unwrap().as_deref().map(|bytes| serde_json::from_slice(bytes).unwrap()).unwrap_or_default()
        }
    }

    impl Vault for FakeVault {
        fn read(&self) -> keyring::Result<Option<Vec<u8>>> {
            self.fail()?;
            Ok(self.item.lock().unwrap().clone())
        }

        fn write(&self, contents: &[u8]) -> keyring::Result<()> {
            self.fail()?;
            // Slow enough that two writers without the lock would overlap.
            std::thread::sleep(std::time::Duration::from_millis(2));
            *self.item.lock().unwrap() = Some(contents.to_vec());
            *self.writes.lock().unwrap() += 1;
            Ok(())
        }

        fn clear(&self) -> keyring::Result<()> {
            self.fail()?;
            *self.item.lock().unwrap() = None;
            Ok(())
        }

        fn legacy_get(&self, connector: &str, account: &str) -> keyring::Result<Option<String>> {
            self.fail()?;
            Ok(self.legacy.lock().unwrap().get(&key(connector, account)).cloned())
        }

        fn legacy_delete(&self, connector: &str, account: &str) -> keyring::Result<()> {
            self.fail()?;
            self.legacy.lock().unwrap().remove(&key(connector, account));
            Ok(())
        }
    }

    fn system(vault: &Arc<FakeVault>) -> (Secrets, PathBuf) {
        let root = std::env::temp_dir().join(format!("openboard-secrets-{}", uuid::Uuid::new_v4()));
        let fallback = root.join("secrets.json");
        (Secrets::System { vault: vault.clone(), fallback }, root)
    }

    #[test]
    fn every_connector_shares_one_item() {
        let vault = Arc::new(FakeVault::default());
        let (secrets, root) = system(&vault);
        secrets.set("s3", "access_key_id", "AKIA").unwrap();
        secrets.set("s3", "secret_access_key", "shh").unwrap();
        secrets.set("github", "token", "ghp").unwrap();
        assert_eq!(
            vault.stored(),
            BTreeMap::from([
                ("github/token".into(), "ghp".into()),
                ("s3/access_key_id".into(), "AKIA".into()),
                ("s3/secret_access_key".into(), "shh".into()),
            ])
        );
        let both = secrets.get_many("s3", &["access_key_id".into(), "secret_access_key".into(), "passphrase".into()]);
        assert_eq!(both.unwrap().len(), 2);
        secrets.delete_many("s3", &["access_key_id".into(), "secret_access_key".into()]).unwrap();
        assert_eq!(vault.stored(), BTreeMap::from([("github/token".into(), "ghp".into())]));
        secrets.delete("github", "token").unwrap();
        assert!(vault.item.lock().unwrap().is_none(), "the last secret takes the item with it");
        assert!(!root.join("secrets.json").exists());
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn secrets_kept_one_item_each_move_into_the_shared_one_once() {
        let vault = Arc::new(FakeVault::default());
        vault.legacy.lock().unwrap().insert("s3/access_key_id".into(), "AKIA".into());
        vault.legacy.lock().unwrap().insert("s3/passphrase".into(), "words".into());
        let (secrets, root) = system(&vault);
        let found = secrets.get_many("s3", &["access_key_id".into(), "passphrase".into()]).unwrap();
        assert_eq!(found.get("passphrase").map(String::as_str), Some("words"));
        assert!(vault.legacy.lock().unwrap().is_empty());
        assert_eq!(vault.stored().len(), 2);
        let writes = *vault.writes.lock().unwrap();
        assert_eq!(writes, 1, "both moved in one write");
        secrets.get("s3", "access_key_id").unwrap();
        assert_eq!(*vault.writes.lock().unwrap(), writes, "a second read writes nothing");
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn writers_in_parallel_lose_nothing() {
        let vault = Arc::new(FakeVault::default());
        let (secrets, root) = system(&vault);
        let file = Secrets::File(root.join("plain.json"));
        let threads: Vec<_> = (0..12)
            .map(|n| {
                let (secrets, file) = (secrets.clone(), file.clone());
                std::thread::spawn(move || {
                    secrets.set(&format!("c{n}"), "token", "x").unwrap();
                    file.set(&format!("c{n}"), "token", "x").unwrap();
                })
            })
            .collect();
        threads.into_iter().for_each(|thread| thread.join().unwrap());
        assert_eq!(vault.stored().len(), 12);
        assert_eq!(file_read(&root.join("plain.json")).unwrap().len(), 12);
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn a_locked_keyring_is_an_error_and_writes_no_file() {
        let vault = Arc::new(FakeVault::default());
        *vault.failure.lock().unwrap() = Some(|| keyring::Error::NoStorageAccess("Locked".into()));
        let (secrets, root) = system(&vault);
        assert!(secrets.set("s3", "token", "x").is_err());
        assert!(secrets.get("s3", "token").is_err());
        assert!(!root.join("secrets.json").exists());
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn a_full_credential_manager_says_so() {
        let vault = Arc::new(FakeVault::default());
        let (secrets, root) = system(&vault);
        secrets.set("s3", "token", "x").unwrap();
        *vault.failure.lock().unwrap() = Some(|| keyring::Error::TooLong("secret".into(), 2560));
        let error = Secrets::write_all(&secrets, &BTreeMap::from([("a/b".into(), "c".into())])).unwrap_err();
        assert!(error.to_string().contains("2560 bytes"), "{error}");
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn without_secret_service_linux_uses_the_file_and_moves_it_back_later() {
        let vault = Arc::new(FakeVault::default());
        *vault.failure.lock().unwrap() = Some(|| keyring::Error::PlatformFailure("Unavailable".into()));
        let (secrets, root) = system(&vault);
        let result = secrets.set("s3", "token", "x");
        if !cfg!(target_os = "linux") {
            assert!(result.is_err(), "only Linux falls back");
            return;
        }
        result.unwrap();
        assert_eq!(secrets.fallback_holding("s3"), Some(root.join("secrets.json")));
        // A keyring appears: reads see the file's secrets, and the next write moves them over.
        *vault.failure.lock().unwrap() = None;
        assert_eq!(secrets.get("s3", "token").unwrap().as_deref(), Some("x"));
        secrets.set("github", "token", "y").unwrap();
        assert_eq!(vault.stored().len(), 2);
        assert!(!root.join("secrets.json").exists());
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn only_a_missing_secret_service_counts_as_no_password_store() {
        assert!(names_no_service(
            "Dbus(D-Bus error: The name org.freedesktop.secrets was not provided (org.freedesktop.DBus.Error.ServiceUnknown))"
        ));
        assert!(names_no_service(
            "Dbus(D-Bus error: Unable to autolaunch a dbus-daemon without a $DISPLAY for X11 (org.freedesktop.DBus.Error.NotSupported))"
        ));
        assert!(names_no_service("Unavailable"));
        assert!(!names_no_service("Locked"));
        assert!(!names_no_service("Prompt"));
        assert!(!names_no_service("Dbus(D-Bus error: Did not receive a reply (org.freedesktop.DBus.Error.NoReply))"));
        let locked = keyring::Error::NoStorageAccess("Locked".into());
        assert!(!no_password_store(&locked));
        let missing = keyring::Error::PlatformFailure("Unavailable".into());
        assert_eq!(no_password_store(&missing), cfg!(target_os = "linux"));
    }

    #[test]
    fn the_fallback_file_is_named_only_when_it_holds_that_connectors_secrets() {
        let vault = Arc::new(FakeVault::default());
        let (secrets, root) = system(&vault);
        let fallback = root.join("secrets.json");
        assert_eq!(secrets.fallback_holding("github"), None);
        file_write(&fallback, &BTreeMap::from([("github/token".into(), "s3cret".into())])).unwrap();
        assert_eq!(secrets.fallback_holding("github"), Some(fallback.clone()));
        assert_eq!(secrets.fallback_holding("s3"), None);
        assert_eq!(Secrets::File(fallback).fallback_holding("github"), None);
        let _ = std::fs::remove_dir_all(&root);
    }
}
