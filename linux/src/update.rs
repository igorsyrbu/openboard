//! Updates from the fork's GitHub releases: a check at start and every six hours, and a sidebar
//! button when a newer version is out. Installing downloads the Linux package, checks it against
//! the SHA-256 GitHub lists for it, and swaps the running executable for the new one. Nothing else
//! is kept: the download is removed, data and settings stay where they are.

use std::path::{Path, PathBuf};
use std::process::Command;
use std::sync::{Arc, Mutex};
use std::time::Duration;

const LATEST: &str = "https://api.github.com/repos/TAnomaly/openboard/releases/latest";
const ASSET: &str = "OpenBoard-linux-x86_64.tar.gz";
const EVERY: Duration = Duration::from_secs(6 * 3600);

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Update {
    pub version: String,
    url: String,
    sha256: String,
}

/// `0.2.10` > `0.2.9`; anything that isn't numbers counts as 0.
fn newer(candidate: &str, current: &str) -> bool {
    let parts =
        |v: &str| v.trim_start_matches('v').split('.').map(|p| p.parse::<u64>().unwrap_or(0)).collect::<Vec<_>>();
    parts(candidate) > parts(current)
}

/// The update a release offers over `current`, if it is newer and has a checksummed Linux package.
fn offered(release: &serde_json::Value, current: &str) -> Option<Update> {
    let version = release["tag_name"].as_str()?.trim_start_matches('v').to_string();
    if !newer(&version, current) {
        return None;
    }
    let asset = release["assets"].as_array()?.iter().find(|a| a["name"] == ASSET)?;
    Some(Update {
        version,
        url: asset["browser_download_url"].as_str()?.to_string(),
        // No checksum, no install: a package we can't check is not run.
        sha256: asset["digest"].as_str()?.strip_prefix("sha256:")?.to_string(),
    })
}

fn agent() -> ureq::Agent {
    ureq::Agent::config_builder().timeout_global(Some(Duration::from_secs(120))).build().into()
}

pub fn check() -> Option<Update> {
    let mut response = agent().get(LATEST).header("User-Agent", "OpenBoard").call().ok()?;
    let release: serde_json::Value = serde_json::from_str(&response.body_mut().read_to_string().ok()?).ok()?;
    offered(&release, env!("CARGO_PKG_VERSION"))
}

/// Development builds (run from `target/`) never replace themselves.
fn installed_exe() -> Option<PathBuf> {
    let exe = std::env::current_exe().ok()?;
    (!exe.components().any(|c| c.as_os_str() == "target")).then_some(exe)
}

fn run(command: &mut Command) -> Result<String, String> {
    let out = command.output().map_err(|e| e.to_string())?;
    if !out.status.success() {
        return Err(String::from_utf8_lossy(&out.stderr).trim().to_string());
    }
    Ok(String::from_utf8_lossy(&out.stdout).to_string())
}

/// Downloads, checks, and swaps in the new executable. Returns its path, to start it.
pub fn install(update: &Update) -> Result<PathBuf, String> {
    let exe = installed_exe().ok_or("This is a development build; update it from the source.")?;
    let dir = std::env::temp_dir().join(format!("openboard-update-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
    let result = unpack_and_swap(update, &dir, &exe);
    let _ = std::fs::remove_dir_all(&dir);
    result.map(|_| exe)
}

fn unpack_and_swap(update: &Update, dir: &Path, exe: &Path) -> Result<(), String> {
    let package = dir.join(ASSET);
    let mut response = agent().get(&update.url).header("User-Agent", "OpenBoard").call().map_err(|e| e.to_string())?;
    let mut file = std::fs::File::create(&package).map_err(|e| e.to_string())?;
    std::io::copy(&mut response.body_mut().as_reader(), &mut file).map_err(|e| e.to_string())?;
    drop(file);
    let sum = run(Command::new("sha256sum").arg(&package))?;
    if sum.split_whitespace().next() != Some(update.sha256.as_str()) {
        return Err("The download doesn't match its checksum; nothing was changed.".into());
    }
    run(Command::new("tar").arg("xzf").arg(&package).arg("-C").arg(dir))?;
    let fresh = dir.join("OpenBoard/openboard");
    // Copy beside the old one, then rename over it: the swap is atomic, and the running process keeps
    // its old file until it exits.
    let staged = exe.with_extension("new");
    std::fs::copy(&fresh, &staged).map_err(|e| e.to_string())?;
    std::fs::rename(&staged, exe).map_err(|e| {
        let _ = std::fs::remove_file(&staged);
        e.to_string()
    })
}

/// Checks in the background; the window reads the result.
pub fn start() -> Arc<Mutex<Option<Update>>> {
    let found = Arc::new(Mutex::new(None));
    if installed_exe().is_none() {
        return found;
    }
    let shared = found.clone();
    std::thread::spawn(move || {
        loop {
            if let Some(update) = check() {
                *shared.lock().unwrap_or_else(|p| p.into_inner()) = Some(update);
            }
            std::thread::sleep(EVERY);
        }
    });
    found
}

#[cfg(test)]
mod tests {
    use super::*;

    // Network: `cargo test -- --ignored`. Installs the latest real release over a scratch file.
    #[test]
    #[ignore]
    fn installs_the_latest_release_over_a_file() {
        let mut response = agent().get(LATEST).header("User-Agent", "OpenBoard").call().unwrap();
        let release: serde_json::Value = serde_json::from_str(&response.body_mut().read_to_string().unwrap()).unwrap();
        let update = offered(&release, "0.0.0").unwrap();
        let dir = std::env::temp_dir().join(format!("openboard-update-test-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let exe = dir.join("openboard");
        std::fs::write(&exe, b"old").unwrap();
        unpack_and_swap(&update, &dir, &exe).unwrap();
        assert!(std::fs::read(&exe).unwrap().starts_with(b"\x7fELF"));
        let bad = Update { sha256: "0".repeat(64), ..update };
        assert!(unpack_and_swap(&bad, &dir, &exe).unwrap_err().contains("checksum"));
        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[test]
    fn compares_versions_as_numbers() {
        assert!(newer("0.2.10", "0.2.9"));
        assert!(newer("v1.0.0", "0.9.9"));
        assert!(!newer("0.2.1", "0.2.1"));
        assert!(!newer("0.2.0", "0.2.1"));
    }

    #[test]
    fn offers_only_newer_checksummed_packages() {
        let release = |tag: &str, digest: Option<&str>| {
            serde_json::json!({ "tag_name": tag, "assets": [
                { "name": "OpenBoard-0.3.0-linux-x86_64.tar.gz", "browser_download_url": "https://x/a", "digest": "sha256:aa" },
                { "name": ASSET, "browser_download_url": "https://x/b", "digest": digest },
            ]})
        };
        let update = offered(&release("v0.3.0", Some("sha256:bb")), "0.2.2").unwrap();
        assert_eq!(
            (update.version.as_str(), update.url.as_str(), update.sha256.as_str()),
            ("0.3.0", "https://x/b", "bb")
        );
        assert_eq!(offered(&release("v0.2.2", Some("sha256:bb")), "0.2.2"), None);
        assert_eq!(offered(&release("v0.3.0", None), "0.2.2"), None, "no checksum, no update");
    }
}
