//! Nextcloud: sign in through the browser (Login Flow v2, which gives this computer its own app
//! password), browse your own files over WebDAV, and link one to a card. Only the server address,
//! your login name, and that app password are kept here; files never are.

use std::path::PathBuf;
use std::time::Duration;

use openboard_core::openproject::settings_path;
use openboard_core::openproject_http::{agent, base64};
use serde_json::{Value, json};

const USER_AGENT: &str = "OpenBoard";

#[derive(Debug, Clone, Default, PartialEq)]
pub struct Account {
    pub url: String,
    pub user: String,
    pub lan_address: String,
}

/// A file or folder, as WebDAV lists it.
#[derive(Debug, Clone, PartialEq)]
pub struct Entry {
    pub name: String,
    /// From your files root, without a leading slash; folders end in `/`.
    pub path: String,
    pub folder: bool,
    pub file_id: String,
}

fn settings_file() -> PathBuf {
    settings_path().with_file_name("nextcloud.json")
}

fn password_file() -> PathBuf {
    settings_path().with_file_name("nextcloud-token")
}

impl Account {
    pub fn load() -> Account {
        let saved: Value = std::fs::read_to_string(settings_file())
            .ok()
            .and_then(|t| serde_json::from_str(&t).ok())
            .unwrap_or_default();
        let text = |key: &str| saved[key].as_str().unwrap_or_default().to_string();
        Account { url: text("url"), user: text("user"), lan_address: text("lan_address") }
    }

    pub fn save(&self) -> Result<(), String> {
        let path = settings_file();
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent).map_err(|e| e.to_string())?;
        }
        let saved = json!({ "url": self.url, "user": self.user, "lan_address": self.lan_address });
        std::fs::write(path, serde_json::to_string_pretty(&saved).unwrap_or_default()).map_err(|e| e.to_string())
    }

    /// Signed in: a login name and an app password on this computer.
    pub fn connected(&self) -> bool {
        !self.user.is_empty() && password().is_some()
    }

    /// The link Nextcloud opens a file or folder by, for whoever may see it.
    pub fn link(&self, entry: &Entry) -> String {
        format!("{}/f/{}", self.url, entry.file_id)
    }
}

fn password() -> Option<String> {
    std::fs::read_to_string(password_file()).ok().map(|t| t.trim().to_string()).filter(|t| !t.is_empty())
}

/// Written readable only by you, like the OpenProject token.
fn save_password(password: &str) -> Result<(), String> {
    use std::io::Write;
    use std::os::unix::fs::OpenOptionsExt;
    let mut file = std::fs::OpenOptions::new()
        .write(true)
        .create(true)
        .truncate(true)
        .mode(0o600)
        .open(password_file())
        .map_err(|e| e.to_string())?;
    file.write_all(password.as_bytes()).map_err(|e| e.to_string())
}

fn client(lan: &str) -> Result<ureq::Agent, String> {
    agent(lan).map_err(|e| e.to_string())
}

fn body(response: &mut ureq::http::Response<ureq::Body>) -> String {
    response.body_mut().read_to_string().unwrap_or_default()
}

fn clean_url(url: &str) -> Result<String, String> {
    let url = url.trim().trim_end_matches('/').to_string();
    if url.starts_with("https://") { Ok(url) } else { Err(format!("'{url}' is not an https:// address.")) }
}

/// Where to send the person to approve this computer, and what to poll with until they have.
pub struct Pending {
    pub login: String,
    endpoint: String,
    token: String,
    lan: String,
}

pub fn begin(url: &str, lan: &str) -> Result<Pending, String> {
    let url = clean_url(url)?;
    let mut response = client(lan)?
        .post(&format!("{url}/index.php/login/v2"))
        .header("User-Agent", USER_AGENT)
        .send_empty()
        .map_err(|e| format!("Can't reach Nextcloud at {url}: {e}"))?;
    let reply: Value =
        serde_json::from_str(&body(&mut response)).map_err(|_| "Nextcloud didn't answer as expected.")?;
    let text = |v: &Value| v.as_str().map(str::to_string).ok_or("Nextcloud didn't answer as expected.".to_string());
    Ok(Pending {
        login: text(&reply["login"])?,
        endpoint: text(&reply["poll"]["endpoint"])?,
        token: text(&reply["poll"]["token"])?,
        lan: lan.to_string(),
    })
}

/// Waits up to 20 minutes (Nextcloud's limit) for the approval, then keeps the app password.
pub fn finish(pending: &Pending, account: &mut Account) -> Result<(), String> {
    let http = client(&pending.lan)?;
    for _ in 0..600 {
        let mut response = http
            .post(&pending.endpoint)
            .header("User-Agent", USER_AGENT)
            .send_form([("token", pending.token.as_str())])
            .map_err(|e| e.to_string())?;
        if response.status() == 200 {
            let reply: Value = serde_json::from_str(&body(&mut response)).map_err(|e| e.to_string())?;
            let (Some(server), Some(user), Some(password)) =
                (reply["server"].as_str(), reply["loginName"].as_str(), reply["appPassword"].as_str())
            else {
                return Err("Nextcloud didn't answer as expected.".into());
            };
            save_password(password)?;
            account.url = clean_url(server)?;
            account.user = user.to_string();
            return account.save();
        }
        std::thread::sleep(Duration::from_secs(2));
    }
    Err("Not approved in time. Connect again.".into())
}

/// Gives the app password back to Nextcloud, then forgets it here.
pub fn disconnect(account: &mut Account) -> Result<(), String> {
    if let Some(password) = password() {
        let auth = format!("Basic {}", base64(format!("{}:{password}", account.user).as_bytes()));
        // Best effort: forgetting it here matters most; it also shows under Security in Nextcloud.
        let _ = client(&account.lan_address)?
            .delete(&format!("{}/ocs/v2.php/core/apppassword", account.url))
            .header("OCS-APIRequest", "true")
            .header("Authorization", &auth)
            .call();
    }
    let _ = std::fs::remove_file(password_file());
    account.user.clear();
    account.save()
}

/// The folder's contents, folders first, as the signed-in person sees them.
pub fn list(account: &Account, folder: &str) -> Result<Vec<Entry>, String> {
    let password = password().ok_or("Not connected to Nextcloud.")?;
    let root = format!("/remote.php/dav/files/{}/", encode(&account.user));
    let url = format!("{}{root}{}", account.url, folder.split('/').map(encode).collect::<Vec<_>>().join("/"));
    let auth = format!("Basic {}", base64(format!("{}:{password}", account.user).as_bytes()));
    let query = r#"<?xml version="1.0"?><d:propfind xmlns:d="DAV:" xmlns:oc="http://owncloud.org/ns"><d:prop><d:resourcetype/><oc:fileid/></d:prop></d:propfind>"#;
    let request = ureq::http::Request::builder()
        .method("PROPFIND")
        .uri(&url)
        .header("Depth", "1")
        .header("Authorization", &auth)
        .header("Content-Type", "application/xml")
        .body(query)
        .map_err(|e| e.to_string())?;
    let mut response = client(&account.lan_address)?.run(request).map_err(|e| format!("Can't reach Nextcloud: {e}"))?;
    match response.status().as_u16() {
        207 => {}
        401 => return Err("Nextcloud refused the sign-in. Connect again in Settings.".into()),
        code => return Err(format!("Nextcloud answered {code}.")),
    }
    let mut entries = parse(&body(&mut response), &root);
    entries.retain(|e| e.path != folder);
    entries.sort_by(|a, b| b.folder.cmp(&a.folder).then(a.name.to_lowercase().cmp(&b.name.to_lowercase())));
    Ok(entries)
}

/// Reads a WebDAV multistatus. Nextcloud always uses the `d:` and `oc:` prefixes.
fn parse(xml: &str, root: &str) -> Vec<Entry> {
    let root = decode(root);
    let between = |text: &str, open: &str, close: &str| -> Option<String> {
        let start = text.find(open)? + open.len();
        Some(text[start..start + text[start..].find(close)?].to_string())
    };
    xml.split("<d:response>")
        .skip(1)
        .filter_map(|block| {
            let href = decode(&between(block, "<d:href>", "</d:href>")?);
            let path = href.split_once(&root)?.1.to_string();
            let folder = block.contains("<d:collection/>");
            let name = path.trim_end_matches('/').rsplit('/').next().unwrap_or_default().to_string();
            let file_id = between(block, "<oc:fileid>", "</oc:fileid>").unwrap_or_default();
            Some(Entry { name, path, folder, file_id })
        })
        .collect()
}

fn encode(part: &str) -> String {
    part.bytes()
        .map(|b| match b {
            b'A'..=b'Z' | b'a'..=b'z' | b'0'..=b'9' | b'-' | b'_' | b'.' | b'~' => (b as char).to_string(),
            _ => format!("%{b:02X}"),
        })
        .collect()
}

fn decode(text: &str) -> String {
    let bytes = text.as_bytes();
    let mut out = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        let hex = bytes
            .get(i + 1..i + 3)
            .and_then(|h| std::str::from_utf8(h).ok())
            .and_then(|h| u8::from_str_radix(h, 16).ok());
        match (bytes[i], hex) {
            (b'%', Some(byte)) => {
                out.push(byte);
                i += 3;
            }
            (byte, _) => {
                out.push(byte);
                i += 1;
            }
        }
    }
    String::from_utf8_lossy(&out).into_owned()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_a_folder_listing() {
        let xml = r#"<?xml version="1.0"?><d:multistatus xmlns:d="DAV:" xmlns:oc="http://owncloud.org/ns">
<d:response><d:href>/remote.php/dav/files/ay%C5%9Fe/Proje/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype><oc:fileid>10</oc:fileid></d:prop></d:propstat></d:response>
<d:response><d:href>/remote.php/dav/files/ay%C5%9Fe/Proje/G%C3%B6vde%20v3.step</d:href><d:propstat><d:prop><d:resourcetype/><oc:fileid>42</oc:fileid></d:prop></d:propstat></d:response>
<d:response><d:href>/remote.php/dav/files/ay%C5%9Fe/Proje/%C3%87izimler/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype><oc:fileid>11</oc:fileid></d:prop></d:propstat></d:response>
</d:multistatus>"#;
        let entries = parse(xml, &format!("/remote.php/dav/files/{}/", encode("ayşe")));
        let rows: Vec<(&str, &str, bool, &str)> =
            entries.iter().map(|e| (e.name.as_str(), e.path.as_str(), e.folder, e.file_id.as_str())).collect();
        assert_eq!(
            rows,
            [
                ("Proje", "Proje/", true, "10"),
                ("Gövde v3.step", "Proje/Gövde v3.step", false, "42"),
                ("Çizimler", "Proje/Çizimler/", true, "11"),
            ]
        );
        let account = Account { url: "https://cloud.example".into(), ..Account::default() };
        assert_eq!(account.link(&entries[1]), "https://cloud.example/f/42");
    }

    #[test]
    fn names_are_escaped_for_the_address() {
        assert_eq!(encode("Gövde v3.step"), "G%C3%B6vde%20v3.step");
        assert_eq!(decode(&encode("a/b ç%")), "a/b ç%");
    }
}
