//! OpenProject API v3 over HTTPS, for [`crate::openproject::sync`]. Built with the `openproject`
//! feature. Auth is an API token (My account → Access tokens) sent as basic auth `apikey:<token>`.

use std::cell::Cell;
use std::time::Duration;

use serde_json::{Value, json};

use crate::error::CoreError;
use crate::openproject::{
    Catalog, Fields, Named, Remote, RemoteProject, RemoteTime, Settings, WorkPackage, iso_duration, iso_millis,
    iso_minutes,
};
use crate::store::ProjectStore;

pub struct Client {
    agent: ureq::Agent,
    base: String,
    auth: String,
    me: Cell<i64>,
    everyone: bool,
}

/// Standard base64, for Basic auth.
pub fn base64(bytes: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::new();
    for chunk in bytes.chunks(3) {
        let n = (u32::from(chunk[0]) << 16)
            | (u32::from(*chunk.get(1).unwrap_or(&0)) << 8)
            | u32::from(*chunk.get(2).unwrap_or(&0));
        for i in 0..4 {
            if i <= chunk.len() {
                out.push(TABLE[(n >> (18 - 6 * i) & 63) as usize] as char);
            } else {
                out.push('=');
            }
        }
    }
    out
}

/// `/api/v3/statuses/7` → 7.
fn id_of(link: &Value) -> Option<i64> {
    link["href"].as_str()?.rsplit('/').next()?.parse().ok()
}

fn href(kind: &str, id: i64) -> Value {
    json!({ "href": format!("/api/v3/{kind}/{id}") })
}

fn work_package(v: &Value) -> Option<WorkPackage> {
    let links = &v["_links"];
    Some(WorkPackage {
        id: v["id"].as_i64()?,
        lock_version: v["lockVersion"].as_i64().unwrap_or(0),
        project: id_of(&links["project"])?,
        updated_at: v["updatedAt"].as_str().and_then(iso_millis).unwrap_or(0),
        assignee: links["assignee"]["title"].as_str().map(str::to_string),
        fields: Fields {
            subject: v["subject"].as_str().unwrap_or("").to_string(),
            // OpenProject stores line breaks as \r\n; the board keeps \n.
            description: v["description"]["raw"].as_str().unwrap_or("").replace("\r\n", "\n"),
            status: id_of(&links["status"]).unwrap_or(0),
            priority: id_of(&links["priority"]).unwrap_or(0),
            kind: id_of(&links["type"]).unwrap_or(0),
            due: v["dueDate"].as_str().map(str::to_string),
            estimate: v["estimatedTime"].as_str().and_then(iso_minutes),
            parent: id_of(&links["parent"]),
        },
    })
}

fn named(v: &Value) -> Named {
    Named {
        id: v["id"].as_i64().unwrap_or(0),
        name: v["name"].as_str().unwrap_or("").to_string(),
        closed: v["isClosed"].as_bool().unwrap_or(false),
        default: v["isDefault"].as_bool().unwrap_or(false),
        position: v["position"].as_i64().unwrap_or(0),
    }
}

/// The JSON for the `changed` fields, as PATCH and POST take it.
fn body(fields: &Fields, changed: &[&str]) -> Value {
    let mut body = json!({ "_links": {} });
    for &key in changed {
        match key {
            "subject" => body["subject"] = json!(fields.subject),
            "description" => body["description"] = json!({ "format": "markdown", "raw": fields.description }),
            "due" => body["dueDate"] = json!(fields.due),
            "estimate" => body["estimatedTime"] = json!(fields.estimate.map(iso_duration)),
            "status" => body["_links"]["status"] = href("statuses", fields.status),
            "priority" => body["_links"]["priority"] = href("priorities", fields.priority),
            "type" => body["_links"]["type"] = href("types", fields.kind),
            "parent" => {
                body["_links"]["parent"] = match fields.parent {
                    Some(id) => href("work_packages", id),
                    None => json!({ "href": null }),
                }
            }
            _ => {}
        }
    }
    body
}

/// Resolves names as usual, and to the office address when that fails.
#[derive(Debug)]
struct LanFallback(std::net::IpAddr);

impl ureq::unversioned::resolver::Resolver for LanFallback {
    fn resolve(
        &self,
        uri: &ureq::http::Uri,
        config: &ureq::config::Config,
        timeout: ureq::unversioned::transport::NextTimeout,
    ) -> Result<ureq::unversioned::resolver::ResolvedSocketAddrs, ureq::Error> {
        ureq::unversioned::resolver::DefaultResolver::default().resolve(uri, config, timeout).or_else(|_| {
            let port = uri.port_u16().unwrap_or(if uri.scheme_str() == Some("http") { 80 } else { 443 });
            let mut found = self.empty();
            found.push(std::net::SocketAddr::new(self.0, port));
            Ok(found)
        })
    }
}

/// An HTTP agent that reports error statuses as responses, and, given an office address, falls back to it
/// when the server's name doesn't resolve (TLS still checks the name).
pub fn agent(lan_address: &str) -> Result<ureq::Agent, CoreError> {
    let config = ureq::Agent::config_builder()
        .timeout_global(Some(Duration::from_secs(30)))
        .http_status_as_error(false)
        // WebDAV (Nextcloud) lists folders with PROPFIND.
        .allow_non_standard_methods(true)
        .build();
    let lan = lan_address.trim();
    if lan.is_empty() {
        return Ok(config.into());
    }
    let lan = lan.parse().map_err(|_| CoreError::invalid(format!("'{lan}' is not an IP address.")))?;
    Ok(ureq::Agent::with_parts(config, ureq::unversioned::transport::DefaultConnector::default(), LanFallback(lan)))
}

impl Client {
    pub fn new(settings: &Settings) -> Result<Self, CoreError> {
        let url = settings.url.trim().trim_end_matches('/');
        if !url.starts_with("https://") && !url.starts_with("http://") {
            return Err(CoreError::invalid(format!("'{url}' is not a server address. Use https://…")));
        }
        let agent = agent(&settings.lan_address)?;
        let auth = format!("Basic {}", base64(format!("apikey:{}", settings.token()?).as_bytes()));
        Ok(Client { agent, base: url.to_string(), auth, me: Cell::new(0), everyone: settings.everyone })
    }

    fn call(
        &self,
        method: &str,
        path: &str,
        query: &[(&str, String)],
        body: Option<&Value>,
    ) -> Result<Value, CoreError> {
        let url = format!("{}{path}", self.base);
        let fail =
            |error: ureq::Error| CoreError::invalid(format!("Can't reach OpenProject at {}: {error}", self.base));
        let mut response = match (method, body) {
            ("GET", _) => {
                let mut request = self.agent.get(&url).header("Authorization", &self.auth);
                for (key, value) in query {
                    request = request.query(*key, value);
                }
                request.call().map_err(fail)?
            }
            (_, body) => {
                let text = body.map(Value::to_string).unwrap_or_else(|| "{}".into());
                let request = match method {
                    "PATCH" => self.agent.patch(&url),
                    _ => self.agent.post(&url),
                };
                request
                    .header("Authorization", &self.auth)
                    .header("Content-Type", "application/json")
                    .send(text.as_bytes())
                    .map_err(fail)?
            }
        };
        let status = response.status().as_u16();
        let text = response.body_mut().read_to_string().unwrap_or_default();
        let value: Value = serde_json::from_str(&text).unwrap_or(Value::Null);
        if (200..300).contains(&status) {
            return Ok(value);
        }
        let message = value["message"].as_str().unwrap_or(text.trim()).chars().take(300).collect::<String>();
        Err(CoreError::invalid(match status {
            401 => "OpenProject refused the token (401). Make a new one under My account → Access tokens.".into(),
            409 => "Changed on the server meanwhile (409); the next sync tries again.".into(),
            _ => format!("OpenProject {status} on {method} {path}: {message}"),
        }))
    }

    /// Every element of a collection, page by page.
    fn elements(&self, path: &str, filters: &Value) -> Result<Vec<Value>, CoreError> {
        let mut all = Vec::new();
        for offset in 1.. {
            let page = self.call(
                "GET",
                path,
                &[("filters", filters.to_string()), ("pageSize", "500".into()), ("offset", offset.to_string())],
                None,
            )?;
            let items = page["_embedded"]["elements"].as_array().cloned().unwrap_or_default();
            let total = page["total"].as_u64().unwrap_or(0) as usize;
            let done = items.is_empty();
            all.extend(items);
            if done || all.len() >= total {
                break;
            }
        }
        Ok(all)
    }

    fn list(&self, path: &str) -> Result<Vec<Named>, CoreError> {
        let page = self.call("GET", path, &[], None)?;
        Ok(page["_embedded"]["elements"].as_array().map(|items| items.iter().map(named).collect()).unwrap_or_default())
    }

    fn me(&self) -> Result<i64, CoreError> {
        if self.me.get() == 0 {
            self.me.set(self.call("GET", "/api/v3/users/me", &[], None)?["id"].as_i64().unwrap_or(0));
        }
        Ok(self.me.get())
    }
}

impl Remote for Client {
    fn catalog(&self) -> Result<Catalog, CoreError> {
        Ok(Catalog {
            me: self.me()?,
            statuses: self.list("/api/v3/statuses")?,
            priorities: self.list("/api/v3/priorities")?,
            types: self.list("/api/v3/types")?,
        })
    }

    fn assigned_open(&self) -> Result<Vec<WorkPackage>, CoreError> {
        let filters = if self.everyone {
            json!([{ "status": { "operator": "*", "values": null } }])
        } else {
            json!([
                { "assignee": { "operator": "=", "values": ["me"] } },
                { "status": { "operator": "o", "values": null } }
            ])
        };
        Ok(self.elements("/api/v3/work_packages", &filters)?.iter().filter_map(work_package).collect())
    }

    fn work_packages(&self, ids: &[i64]) -> Result<Vec<WorkPackage>, CoreError> {
        let mut found = Vec::new();
        for chunk in ids.chunks(100) {
            let values: Vec<String> = chunk.iter().map(i64::to_string).collect();
            let filters = json!([
                { "id": { "operator": "=", "values": values } },
                { "status": { "operator": "*", "values": null } }
            ]);
            match self.elements("/api/v3/work_packages", &filters) {
                Ok(list) => found.extend(list.iter().filter_map(work_package)),
                // OpenProject 17 refuses the whole filter when one id is gone: ask one by one, and leave out
                // the ones it can't find, so they count as gone. Other failures stop the sync as before.
                Err(error) if error.to_string().starts_with("OpenProject 400") => {
                    for id in chunk {
                        match self.call("GET", &format!("/api/v3/work_packages/{id}"), &[], None) {
                            Ok(v) => found.extend(work_package(&v)),
                            Err(gone) if gone.to_string().starts_with("OpenProject 404") => {}
                            Err(other) => return Err(other),
                        }
                    }
                }
                Err(error) => return Err(error),
            }
        }
        Ok(found)
    }

    fn project(&self, key: &str) -> Result<RemoteProject, CoreError> {
        let v = self.call("GET", &format!("/api/v3/projects/{}", key.trim()), &[], None)?;
        Ok(RemoteProject {
            id: v["id"].as_i64().ok_or_else(|| CoreError::invalid(format!("No OpenProject project '{key}'.")))?,
            identifier: v["identifier"].as_str().unwrap_or("").into(),
            name: v["name"].as_str().unwrap_or("").into(),
        })
    }

    fn allowed_statuses(&self, wp: &WorkPackage) -> Result<Vec<i64>, CoreError> {
        let form = self.call(
            "POST",
            &format!("/api/v3/work_packages/{}/form", wp.id),
            &[],
            Some(&json!({ "lockVersion": wp.lock_version })),
        )?;
        let allowed = &form["_embedded"]["schema"]["status"]["_links"]["allowedValues"];
        let mut ids: Vec<i64> = allowed.as_array().map(|a| a.iter().filter_map(id_of).collect()).unwrap_or_default();
        ids.push(wp.fields.status);
        Ok(ids)
    }

    fn update(&self, wp: &WorkPackage, fields: &Fields, changed: &[&str]) -> Result<WorkPackage, CoreError> {
        let mut payload = body(fields, changed);
        payload["lockVersion"] = json!(wp.lock_version);
        let saved = self.call("PATCH", &format!("/api/v3/work_packages/{}", wp.id), &[], Some(&payload))?;
        work_package(&saved).ok_or_else(|| CoreError::invalid("OpenProject answered without a work package."))
    }

    fn create(&self, project: i64, fields: &Fields) -> Result<WorkPackage, CoreError> {
        let mut keys = vec!["subject", "description", "priority", "type", "due", "estimate", "parent"];
        // A new work package starts in the type's first status; another one is a workflow step.
        let catalog_default = self.list("/api/v3/statuses")?.into_iter().find(|s| s.default).map(|s| s.id);
        if Some(fields.status) != catalog_default {
            keys.push("status");
        }
        let mut payload = body(fields, &keys);
        payload["_links"]["assignee"] = href("users", self.me()?);
        let saved = self.call("POST", &format!("/api/v3/projects/{project}/work_packages"), &[], Some(&payload))?;
        work_package(&saved).ok_or_else(|| CoreError::invalid("OpenProject answered without a work package."))
    }

    fn time_entries(&self, ids: &[i64]) -> Result<Vec<RemoteTime>, CoreError> {
        let mut entries = Vec::new();
        for chunk in ids.chunks(100) {
            let values: Vec<String> = chunk.iter().map(i64::to_string).collect();
            let me = json!({ "user": { "operator": "=", "values": ["me"] } });
            // OpenProject 17+ logs time on a polymorphic entity; older servers only know `work_package`.
            let current = json!([me, { "entity_type": { "operator": "=", "values": ["WorkPackage"] } },
                { "entity_id": { "operator": "=", "values": values } }]);
            let legacy = json!([me, { "work_package": { "operator": "=", "values": values } }]);
            let found = self
                .elements("/api/v3/time_entries", &current)
                .or_else(|_| self.elements("/api/v3/time_entries", &legacy))?;
            for v in found {
                let links = &v["_links"];
                let Some(work_package) = id_of(&links["workPackage"]).or_else(|| id_of(&links["entity"])) else {
                    continue;
                };
                entries.push(RemoteTime {
                    id: v["id"].as_i64().unwrap_or(0),
                    work_package,
                    spent_on: v["spentOn"].as_str().unwrap_or("").into(),
                    minutes: v["hours"].as_str().and_then(iso_minutes).unwrap_or(0),
                    comment: v["comment"]["raw"].as_str().unwrap_or("").into(),
                });
            }
        }
        Ok(entries)
    }

    fn last_editor(&self, wp: i64) -> Option<String> {
        let activities = self.call("GET", &format!("/api/v3/work_packages/{wp}/activities"), &[], None).ok()?;
        // Activities link the user without a name: one more call, only for work packages that changed there.
        let user =
            activities["_embedded"]["elements"].as_array()?.last()?["_links"]["user"]["href"].as_str()?.to_string();
        self.call("GET", &user, &[], None).ok()?["name"].as_str().map(str::to_string)
    }

    fn log_time(&self, wp: i64, spent_on: &str, minutes: i64, comment: &str) -> Result<i64, CoreError> {
        let mut payload = json!({
            "spentOn": spent_on,
            "hours": iso_duration(minutes),
            "comment": { "format": "plain", "raw": comment },
            "_links": { "workPackage": href("work_packages", wp), "user": href("users", self.me()?) }
        });
        // Some servers require an activity: take the form's default (or first) one and try again.
        let saved = match self.call("POST", "/api/v3/time_entries", &[], Some(&payload)) {
            Ok(saved) => saved,
            Err(first) => {
                let form = self.call("POST", "/api/v3/time_entries/form", &[], Some(&payload))?;
                let activity = &form["_embedded"]["payload"]["_links"]["activity"];
                let activity = if activity["href"].is_string() {
                    activity.clone()
                } else {
                    form["_embedded"]["schema"]["activity"]["_links"]["allowedValues"][0].clone()
                };
                if !activity["href"].is_string() {
                    return Err(first);
                }
                payload["_links"]["activity"] = json!({ "href": activity["href"] });
                self.call("POST", "/api/v3/time_entries", &[], Some(&payload))?
            }
        };
        saved["id"].as_i64().ok_or_else(|| CoreError::invalid("OpenProject answered without a time entry."))
    }
}

/// Signs in with `settings` and returns your name on the server: a connection check.
pub fn check(settings: &Settings) -> Result<String, CoreError> {
    let me = Client::new(settings)?.call("GET", "/api/v3/users/me", &[], None)?;
    Ok(me["name"].as_str().unwrap_or("").to_string())
}

/// Links a local project to an OpenProject project (identifier or id) and gives it the sync label.
/// Returns the OpenProject project's name.
pub fn link(store: &ProjectStore, project_id: &str, openproject: &str) -> Result<String, CoreError> {
    let settings = Settings::load()?;
    let remote = Client::new(&settings)?.project(openproject)?;
    crate::openproject::link_project(store, project_id, remote.id)?;
    let labels = store.labels(project_id.to_string())?;
    if !labels.iter().any(|l| l.name.eq_ignore_ascii_case(&settings.label)) {
        store.create_label(project_id.to_string(), settings.label.clone(), "blue".into())?;
    }
    Ok(remote.name)
}

/// `openboard op setup|link|sync`.
pub fn command(store: &ProjectStore, tool: &str, args: &Value, project_id: Option<String>) -> Result<Value, CoreError> {
    match tool {
        "op_setup" => {
            let text = |key: &str| args[key].as_str().map(str::to_string);
            let mut settings = Settings::load().unwrap_or_default();
            if let Some(url) = text("url") {
                settings.url = url;
            }
            if let Some(file) = text("token_file") {
                settings.token_file = file;
            }
            settings.label = text("label").filter(|l| !l.trim().is_empty()).unwrap_or(if settings.label.is_empty() {
                "OpenProject".into()
            } else {
                settings.label
            });
            let client = Client::new(&settings)?;
            let me = client.call("GET", "/api/v3/users/me", &[], None)?;
            settings.save()?;
            Ok(
                json!({ "url": settings.url, "user": me["name"], "label": settings.label, "saved": crate::openproject::settings_path() }),
            )
        }
        "op_link" => {
            let project_id =
                project_id.ok_or_else(|| CoreError::invalid("Which project? openboard op link KEY <openproject>"))?;
            let name = link(store, &project_id, args["openproject"].as_str().unwrap_or(""))?;
            let label = Settings::load()?.label;
            Ok(json!({ "linked": name, "next": format!("Label tasks '{label}' to send them; run openboard op sync.") }))
        }
        "op_sync" => {
            let settings = Settings::load()?;
            let report = crate::openproject::sync(store, &Client::new(&settings)?, &settings)?;
            serde_json::to_value(report).map_err(|error| CoreError::invalid(error.to_string()))
        }
        other => Err(CoreError::invalid(format!("Unknown command {other}."))),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn encodes_basic_auth_and_reads_work_packages() {
        assert_eq!(base64(b"apikey:abc"), "YXBpa2V5OmFiYw==");
        assert_eq!(base64(b"ab"), "YWI=");
        let wp = work_package(&json!({
            "id": 301, "lockVersion": 4, "subject": "Homepage", "description": { "raw": "a\r\nb" },
            "dueDate": "2026-12-20", "estimatedTime": "PT2H30M", "updatedAt": "2026-12-06T18:00:00Z",
            "_links": {
                "project": { "href": "/api/v3/projects/8" }, "status": { "href": "/api/v3/statuses/7" },
                "priority": { "href": "/api/v3/priorities/9" }, "type": { "href": "/api/v3/types/1" },
                "parent": { "href": null }
            }
        }))
        .unwrap();
        assert_eq!((wp.id, wp.lock_version, wp.project), (301, 4, 8));
        assert_eq!(wp.fields.description, "a\nb");
        assert_eq!(
            (wp.fields.status, wp.fields.priority, wp.fields.estimate, wp.fields.parent),
            (7, 9, Some(150), None)
        );
        let sent = body(&wp.fields, &["status", "parent", "estimate", "description"]);
        assert_eq!(sent["_links"]["status"]["href"], "/api/v3/statuses/7");
        assert!(sent["_links"]["parent"]["href"].is_null());
        assert_eq!(sent["estimatedTime"], "PT2H30M");
        assert!(sent.get("subject").is_none(), "only changed fields go out");
    }
}

#[cfg(test)]
mod lan_tests {
    use ureq::unversioned::resolver::Resolver;

    #[test]
    fn an_unknown_name_falls_back_to_the_office_address() {
        let fallback = super::LanFallback("10.0.0.20".parse().unwrap());
        let uri: ureq::http::Uri = "https://openboard-test.invalid/api/v3".parse().unwrap();
        let config = ureq::Agent::config_builder().build();
        let timeout = ureq::unversioned::transport::NextTimeout::default();
        let found = fallback.resolve(&uri, &config, timeout).unwrap();
        assert_eq!(found.iter().map(|a| a.to_string()).collect::<Vec<_>>(), ["10.0.0.20:443"]);
    }
}
