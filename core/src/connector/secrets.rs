//! Connector secrets (tokens, passwords), kept outside the store: the Keychain on a Mac, Credential
//! Manager on Windows, Secret Service on Linux. Where there is none (a Linux server), or when
//! `OPENBOARD_SECRETS=file` says so (tests, headless use), a file only its owner can read.

use std::collections::BTreeMap;
use std::path::PathBuf;

use crate::error::CoreError;

#[derive(Debug, Clone)]
pub enum Secrets {
    System { fallback: PathBuf },
    File(PathBuf),
}

impl Secrets {
    /// The store for connectors kept in `root`; the file, when used, is `root/secrets.json`.
    pub fn for_root(root: &std::path::Path) -> Secrets {
        let file = root.join("secrets.json");
        match std::env::var("OPENBOARD_SECRETS").as_deref() {
            Ok("file") => Secrets::File(file),
            _ => Secrets::System { fallback: file },
        }
    }

    pub fn set(&self, connector: &str, account: &str, value: &str) -> Result<(), CoreError> {
        match self {
            Secrets::File(path) => file_set(path, connector, account, Some(value)),
            Secrets::System { fallback } => match entry(connector, account).and_then(|e| e.set_password(value)) {
                Ok(()) => Ok(()),
                Err(_) if cfg!(target_os = "linux") => file_set(fallback, connector, account, Some(value)),
                Err(error) => Err(failed(error)),
            },
        }
    }

    pub fn get(&self, connector: &str, account: &str) -> Result<Option<String>, CoreError> {
        match self {
            Secrets::File(path) => Ok(file_read(path)?.remove(&file_key(connector, account))),
            Secrets::System { fallback } => match entry(connector, account).and_then(|e| e.get_password()) {
                Ok(value) => Ok(Some(value)),
                Err(keyring::Error::NoEntry) => Ok(None),
                Err(_) if cfg!(target_os = "linux") => Ok(file_read(fallback)?.remove(&file_key(connector, account))),
                Err(error) => Err(failed(error)),
            },
        }
    }

    pub fn delete(&self, connector: &str, account: &str) -> Result<(), CoreError> {
        match self {
            Secrets::File(path) => file_set(path, connector, account, None),
            Secrets::System { fallback } => {
                match entry(connector, account).and_then(|e| e.delete_credential()) {
                    Ok(()) | Err(keyring::Error::NoEntry) => {}
                    Err(_) if cfg!(target_os = "linux") => {}
                    Err(error) => return Err(failed(error)),
                }
                // A value kept in the fallback file goes too.
                if fallback.exists() { file_set(fallback, connector, account, None) } else { Ok(()) }
            }
        }
    }
}

fn entry(connector: &str, account: &str) -> keyring::Result<keyring::Entry> {
    keyring::Entry::new(&format!("OpenBoard connector {connector}"), account)
}

fn failed(error: keyring::Error) -> CoreError {
    CoreError::Storage { message: format!("The system's password store refused: {error}") }
}

fn file_key(connector: &str, account: &str) -> String {
    format!("{connector}/{account}")
}

fn file_read(path: &PathBuf) -> Result<BTreeMap<String, String>, CoreError> {
    match std::fs::read_to_string(path) {
        Ok(text) => serde_json::from_str(&text)
            .map_err(|_| CoreError::Storage { message: format!("{} isn't a secrets file.", path.display()) }),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(BTreeMap::new()),
        Err(error) => Err(error.into()),
    }
}

fn file_set(path: &PathBuf, connector: &str, account: &str, value: Option<&str>) -> Result<(), CoreError> {
    let mut secrets = file_read(path)?;
    match value {
        Some(value) => secrets.insert(file_key(connector, account), value.to_string()),
        None => secrets.remove(&file_key(connector, account)),
    };
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent)?;
    }
    let text = serde_json::to_string_pretty(&secrets).unwrap_or_default();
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
