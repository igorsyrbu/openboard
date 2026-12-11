//! Resolves Git commit references against a project's local working tree.
//! Repository paths stay machine-local and are never exported in JSON files.

use std::path::Path;
use std::process::Command;

use crate::error::CoreError;
use crate::model::CommitInfo;

/// Validates a raw hex commit hash (7 to 40 hex digits) when no local repo path is configured.
pub(crate) fn normalize_hash(reference: &str) -> Result<String, CoreError> {
    let trimmed = reference.trim().to_ascii_lowercase();
    let valid = (7..=40).contains(&trimmed.len()) && trimmed.chars().all(|c| c.is_ascii_hexdigit());
    if valid {
        Ok(trimmed)
    } else {
        Err(CoreError::invalid(
            "Enter a 7- to 40-character commit hash, or set a local Git repository path in Project Settings to resolve refs.",
        ))
    }
}

/// Resolves `reference` (hash, branch, tag, `HEAD`, etc.) inside `repo_path` via `git show`.
pub(crate) fn resolve_commit(repo_path: &str, reference: &str) -> Result<CommitInfo, CoreError> {
    let repo = repo_path.trim();
    if repo.is_empty() {
        return Err(CoreError::invalid("This project has no local Git repository path configured."));
    }
    if !Path::new(repo).exists() {
        return Err(CoreError::invalid(format!("Git repository path '{repo}' does not exist.")));
    }
    let rev = reference.trim();
    if rev.is_empty() || rev.starts_with('-') {
        return Err(CoreError::invalid("Commit reference cannot be empty or start with '-'."));
    }

    let mut command = Command::new("git");
    command.args(["-C", repo, "show", "-s", "--format=%H%x1f%h%x1f%ct%x1f%an%x1f%s%x1f%b", rev, "--"]);
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        command.creation_flags(CREATE_NO_WINDOW);
    }

    let output = command
        .output()
        .map_err(|error| CoreError::invalid(format!("Could not run `git` to resolve '{rev}': {error}")))?;
    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
        return Err(CoreError::invalid(if stderr.is_empty() {
            format!("Could not resolve commit '{rev}' in '{repo}'.")
        } else {
            format!("Could not resolve commit '{rev}': {stderr}")
        }));
    }

    let text = String::from_utf8_lossy(&output.stdout);
    let mut parts = text.splitn(6, '\x1f');
    let hash = parts.next().unwrap_or("").trim().to_string();
    let short_hash = parts.next().unwrap_or("").trim().to_string();
    let seconds: i64 = parts
        .next()
        .unwrap_or("")
        .trim()
        .parse()
        .map_err(|_| CoreError::invalid(format!("Unexpected timestamp from git for '{rev}'.")))?;
    let author = parts.next().unwrap_or("").trim().to_string();
    let subject = parts.next().unwrap_or("").trim().to_string();
    let body = parts.next().unwrap_or("").trim().to_string();

    if hash.is_empty() {
        return Err(CoreError::invalid(format!("Could not resolve commit '{rev}'.")));
    }

    Ok(CommitInfo { hash, short_hash, subject, body, author, committed_at: seconds * 1000 })
}
