use std::cmp::Ordering;
use std::collections::HashMap;

use rusqlite::Connection;

use crate::db;
use crate::error::CoreError;
use crate::model::{Module, Project, TaskItem, TaskStatus};

#[derive(Debug, Clone, PartialEq, Eq, Default, serde::Serialize, serde::Deserialize)]
#[cfg_attr(feature = "uniffi", derive(uniffi::Record))]
pub struct SearchResults {
    pub projects: Vec<Project>,
    pub tasks: Vec<TaskItem>,
    pub modules: Vec<Module>,
}

const MAX_OTHER_RESULTS: usize = 8;

/// Computes a 64-bit UTF-8 byte-bigram bloom mask for `s`.
///
/// Any substring `needle` of `haystack` shares every 2-byte window, so
/// `(bigram_bloom(haystack) & bigram_bloom(needle)) == bigram_bloom(needle)` holds with zero
/// false negatives across all scripts (ASCII, Latin, Arabic, CJK, Cyrillic, Emoji).
/// Single-byte strings return `0`, which always passes the bitmask check.
#[inline]
fn bigram_bloom(s: &str) -> u64 {
    let bytes = s.as_bytes();
    if bytes.len() < 2 {
        return 0;
    }
    let mut mask = 0u64;
    for w in bytes.windows(2) {
        let h = (w[0] as u32).wrapping_mul(31).wrapping_add(w[1] as u32);
        mask |= 1u64 << (h & 63);
    }
    mask
}

#[inline]
fn split_title_words(title_lower: &str) -> Vec<String> {
    title_lower.split(|c: char| !c.is_alphanumeric()).filter(|part| !part.is_empty()).map(str::to_string).collect()
}

#[derive(Default)]
pub(crate) struct SearchIndex {
    version: Option<(u64, i64)>,
    projects: Vec<IndexedProject>,
    project_index: HashMap<String, usize>,
}

struct IndexedProject {
    project: Project,
    name: String,
    key: String,
    notes: String,
    labels_by_id: HashMap<String, String>,
    modules_by_id: HashMap<String, String>,
    modules: Vec<(Module, String)>,
    tasks: Vec<IndexedTask>,
    task_index: HashMap<String, usize>,
}

struct IndexedTask {
    task: TaskItem,
    id: String,
    title: String,
    title_words: Vec<String>,
    notes: String,
    labels: Vec<String>,
    module: Option<String>,
    attachments: Vec<String>,
    meta_bloom: u64,
    notes_bloom: u64,
    all_bloom: u64,
}

impl SearchIndex {
    /// Incrementally updates or inserts a single task in the cached search index when no external
    /// writes or unrelated mutations intervened since the index was last synchronized.
    pub(crate) fn patch_task(&mut self, conn: &Connection, changes_before: u64, task: &TaskItem) {
        let Ok(data_version) = read_data_version(conn) else {
            return;
        };
        if self.version != Some((changes_before, data_version)) {
            return;
        }
        let Some(&proj_idx) = self.project_index.get(&task.project_id) else {
            // Task belongs to an archived or untracked project: stay in sync without rebuilding.
            self.version = Some((conn.total_changes(), data_version));
            return;
        };
        let project = &mut self.projects[proj_idx];
        if task.archived_at.is_some() {
            project.remove_task(&task.id);
            self.version = Some((conn.total_changes(), data_version));
            return;
        }
        let attachments = if let Some(&existing_idx) = project.task_index.get(&task.id) {
            project.tasks[existing_idx].attachments.clone()
        } else {
            match db::attachments(conn, Some(&task.id)) {
                Ok(list) => list.into_iter().map(|a| a.filename.to_lowercase()).collect(),
                Err(_) => return,
            }
        };
        let indexed =
            IndexedTask::build(task.clone(), &project.key, &project.labels_by_id, &project.modules_by_id, attachments);
        if let Some(&existing_idx) = project.task_index.get(&task.id) {
            project.tasks[existing_idx] = indexed;
        } else {
            let new_idx = project.tasks.len();
            project.task_index.insert(task.id.clone(), new_idx);
            project.tasks.push(indexed);
        }
        self.version = Some((conn.total_changes(), data_version));
    }

    /// Incrementally removes a deleted task from the cached search index.
    pub(crate) fn remove_task(&mut self, conn: &Connection, changes_before: u64, task_id: &str) {
        let Ok(data_version) = read_data_version(conn) else {
            return;
        };
        if self.version != Some((changes_before, data_version)) {
            return;
        }
        for project in &mut self.projects {
            if project.remove_task(task_id) {
                break;
            }
        }
        self.version = Some((conn.total_changes(), data_version));
    }

    /// Incrementally updates a task's indexed attachment filenames after add/remove attachment.
    pub(crate) fn patch_attachments(&mut self, conn: &Connection, changes_before: u64, task_id: &str) {
        let Ok(data_version) = read_data_version(conn) else {
            return;
        };
        if self.version != Some((changes_before, data_version)) {
            return;
        }
        let Ok(list) = db::attachments(conn, Some(task_id)) else {
            return;
        };
        let filenames: Vec<String> = list.into_iter().map(|a| a.filename.to_lowercase()).collect();
        for project in &mut self.projects {
            if let Some(&idx) = project.task_index.get(task_id) {
                let entry = &mut project.tasks[idx];
                entry.attachments = filenames;
                entry.recompute_meta_bloom();
                break;
            }
        }
        self.version = Some((conn.total_changes(), data_version));
    }

    pub(crate) fn search(&mut self, conn: &Connection, query: &str, limit: u32) -> Result<SearchResults, CoreError> {
        let words: Vec<String> = query.split_whitespace().map(str::to_lowercase).collect();
        if words.is_empty() {
            return Ok(SearchResults::default());
        }
        let word_blooms: Vec<u64> = words.iter().map(|w| bigram_bloom(w)).collect();
        let word_has_dash: Vec<bool> = words.iter().map(|w| w.contains('-')).collect();

        let version = (conn.total_changes(), read_data_version(conn)?);
        if self.version != Some(version) {
            let snapshot = conn.unchecked_transaction()?;
            let mut attachments_by_task: HashMap<String, Vec<String>> = HashMap::new();
            for attachment in db::attachments(&snapshot, None)? {
                attachments_by_task.entry(attachment.task_id).or_default().push(attachment.filename.to_lowercase());
            }
            let projects = db::projects(&snapshot, false)?
                .into_iter()
                .map(|project| IndexedProject::load(&snapshot, project, &attachments_by_task))
                .collect::<Result<Vec<_>, _>>()?;
            snapshot.commit()?;
            let project_index = projects.iter().enumerate().map(|(i, p)| (p.project.id.clone(), i)).collect();
            self.projects = projects;
            self.project_index = project_index;
            self.version = Some(version);
        }

        let mut results = SearchResults::default();
        let mut scored_tasks: Vec<(u64, usize, &TaskItem)> = Vec::new();
        let mut proj_hits = Vec::with_capacity(words.len());
        let mut order = 0usize;

        for project in &self.projects {
            proj_hits.clear();
            let mut required_task_bloom = 0u64;
            for (i, word) in words.iter().enumerate() {
                let hit = project.name.contains(word.as_str()) || project.key.contains(word.as_str());
                proj_hits.push(hit);
                if !hit {
                    required_task_bloom |= word_blooms[i];
                }
            }

            if results.projects.len() < MAX_OTHER_RESULTS
                && words.iter().enumerate().all(|(i, word)| proj_hits[i] || project.notes.contains(word.as_str()))
            {
                results.projects.push(project.project.clone());
            }
            for (module, text) in &project.modules {
                if results.modules.len() == MAX_OTHER_RESULTS {
                    break;
                }
                if words.iter().any(|word| text.contains(word.as_str()))
                    && words.iter().enumerate().all(|(i, word)| text.contains(word.as_str()) || proj_hits[i])
                {
                    results.modules.push(module.clone());
                }
            }
            if limit > 0 {
                for task in &project.tasks {
                    let idx = order;
                    order += 1;
                    // Single bitwise check rejects non-matching tasks without scanning strings.
                    if (task.all_bloom & required_task_bloom) != required_task_bloom {
                        continue;
                    }
                    if let Some(score) = task.score(&words, &word_blooms, &word_has_dash, &proj_hits) {
                        scored_tasks.push((score, idx, &task.task));
                    }
                }
            }
        }

        let cmp = |(a_score, a_idx, a): &(u64, usize, &TaskItem),
                   (b_score, b_idx, b): &(u64, usize, &TaskItem)|
         -> Ordering {
            b_score
                .cmp(a_score)
                .then(b.created_at.cmp(&a.created_at))
                .then(b.number.cmp(&a.number))
                .then(a_idx.cmp(b_idx))
        };
        let limit_usize = limit as usize;
        if scored_tasks.len() > limit_usize && limit_usize > 0 {
            scored_tasks.select_nth_unstable_by(limit_usize, cmp);
            scored_tasks.truncate(limit_usize);
        }
        scored_tasks.sort_unstable_by(cmp);
        results.tasks = scored_tasks.into_iter().take(limit_usize).map(|(_, _, task)| task.clone()).collect();
        Ok(results)
    }
}

#[inline]
fn read_data_version(conn: &Connection) -> Result<i64, CoreError> {
    Ok(conn.prepare_cached("PRAGMA data_version")?.query_row([], |row| row.get(0))?)
}

impl IndexedProject {
    fn load(
        conn: &Connection,
        project: Project,
        attachments_by_task: &HashMap<String, Vec<String>>,
    ) -> Result<Self, CoreError> {
        let name = project.name.to_lowercase();
        let key = project.key.to_lowercase();
        let notes = project.notes.to_lowercase();
        let labels_by_id: HashMap<_, _> =
            db::labels(conn, &project.id)?.into_iter().map(|label| (label.id, label.name.to_lowercase())).collect();
        let modules = db::modules(conn, Some(&project.id))?;
        let modules_by_id: HashMap<_, _> =
            modules.iter().map(|module| (module.id.clone(), module.name.to_lowercase())).collect();
        let raw_tasks = db::tasks_in_project(conn, &project.id)?;
        let mut tasks = Vec::with_capacity(raw_tasks.len());
        let mut task_index = HashMap::with_capacity(raw_tasks.len());
        for task in raw_tasks {
            let attachments = attachments_by_task.get(&task.id).cloned().unwrap_or_default();
            let idx = tasks.len();
            task_index.insert(task.id.clone(), idx);
            tasks.push(IndexedTask::build(task, &key, &labels_by_id, &modules_by_id, attachments));
        }
        let modules = modules
            .into_iter()
            .map(|module| {
                let text = format!("{} {}", module.name.to_lowercase(), module.description.to_lowercase());
                (module, text)
            })
            .collect();
        Ok(Self { project, name, key, notes, labels_by_id, modules_by_id, modules, tasks, task_index })
    }

    fn remove_task(&mut self, task_id: &str) -> bool {
        let Some(idx) = self.task_index.remove(task_id) else {
            return false;
        };
        self.tasks.swap_remove(idx);
        if idx < self.tasks.len() {
            let moved_id = self.tasks[idx].task.id.clone();
            self.task_index.insert(moved_id, idx);
        }
        true
    }
}

impl IndexedTask {
    fn build(
        task: TaskItem,
        project_key_lower: &str,
        labels_by_id: &HashMap<String, String>,
        modules_by_id: &HashMap<String, String>,
        attachments: Vec<String>,
    ) -> Self {
        let id = format!("{project_key_lower}-{}", task.number);
        let title = task.title.to_lowercase();
        let title_words = split_title_words(&title);
        let notes = task.notes.to_lowercase();
        let labels: Vec<String> = task.label_ids.iter().filter_map(|lid| labels_by_id.get(lid).cloned()).collect();
        let module = task.module_id.as_deref().and_then(|mid| modules_by_id.get(mid).cloned());
        let notes_bloom = bigram_bloom(&notes);
        let mut indexed = Self {
            task,
            id,
            title,
            title_words,
            notes,
            labels,
            module,
            attachments,
            meta_bloom: 0,
            notes_bloom,
            all_bloom: 0,
        };
        indexed.recompute_meta_bloom();
        indexed
    }

    fn recompute_meta_bloom(&mut self) {
        let mut meta = bigram_bloom(&self.id) | bigram_bloom(&self.title);
        for label in &self.labels {
            meta |= bigram_bloom(label);
        }
        if let Some(module) = &self.module {
            meta |= bigram_bloom(module);
        }
        for name in &self.attachments {
            meta |= bigram_bloom(name);
        }
        self.meta_bloom = meta;
        self.all_bloom = meta | self.notes_bloom;
    }

    #[inline]
    fn score(&self, words: &[String], word_blooms: &[u64], word_has_dash: &[bool], proj_hits: &[bool]) -> Option<u64> {
        let mut score = 0;
        let mut hits_task = false;
        for (i, word) in words.iter().enumerate() {
            let word = word.as_str();
            let wb = word_blooms[i];
            let hit = if (self.meta_bloom & wb) == wb {
                if self.id == word {
                    100
                } else if word_has_dash[i] && self.id.starts_with(word) {
                    80
                } else if self.title.starts_with(word) {
                    40
                } else if self.title_words.iter().any(|part| part.starts_with(word)) {
                    30
                } else if self.title.contains(word) {
                    20
                } else if self.labels.iter().any(|label| label.contains(word)) {
                    12
                } else if self.module.as_ref().is_some_and(|name| name.contains(word)) {
                    10
                } else if self.attachments.iter().any(|name| name.contains(word)) {
                    8
                } else if (self.notes_bloom & wb) == wb && self.notes.contains(word) {
                    6
                } else if proj_hits[i] {
                    1
                } else {
                    return None;
                }
            } else if (self.notes_bloom & wb) == wb && self.notes.contains(word) {
                6
            } else if proj_hits[i] {
                1
            } else {
                return None;
            };
            hits_task |= hit > 1;
            score += hit;
        }
        hits_task.then_some(score + if self.task.status != TaskStatus::Done { 5 } else { 0 })
    }
}

#[cfg(test)]
mod tests {
    use crate::store::ProjectStore;

    #[test]
    fn search_indexes_attachment_filenames_ranks_above_notes_and_refreshes_on_remove() {
        let root = std::env::temp_dir().join(format!("openboard-search-attach-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&root).unwrap();
        let src = root.join("Q4-Invoice.PDF");
        std::fs::write(&src, b"%PDF-1.4").unwrap();

        let store = ProjectStore::open(root.join("OpenBoard.sqlite").to_string_lossy().into_owned()).unwrap();
        let project = store.create_project("Finance".into()).unwrap();
        let todo = store
            .lanes(project.id.clone())
            .unwrap()
            .into_iter()
            .find(|lane| lane.status == crate::model::TaskStatus::Todo)
            .unwrap();
        let notes_task = store.create_task(todo.id.clone(), "Check email".into(), false).unwrap();
        store.update_task(crate::model::TaskItem { notes: "waiting on invoice".into(), ..notes_task.clone() }).unwrap();
        let file_task = store.create_task(todo.id, "Vendor payment".into(), false).unwrap();

        // Warm cache before adding attachment to confirm invalidation works.
        assert_eq!(store.search_tasks("invoice".into(), 10).unwrap().len(), 1);

        let attached = store.add_attachment(file_task.id.clone(), src.to_string_lossy().into_owned(), None).unwrap();
        let hits = store.search_tasks("finance invoice".into(), 10).unwrap();
        assert_eq!(hits.len(), 2);
        assert_eq!(hits[0].id, file_task.id);
        assert_eq!(hits[1].id, notes_task.id);

        store.remove_attachment(attached.id).unwrap();
        let after = store.search_tasks("invoice".into(), 10).unwrap();
        assert_eq!(after.iter().map(|t| t.id.as_str()).collect::<Vec<_>>(), vec![notes_task.id.as_str()]);

        drop(store);
        std::fs::remove_dir_all(&root).unwrap();
    }

    #[test]
    fn incremental_index_updates_handle_edits_labels_archive_restore_with_attachments_and_delete() {
        let root = std::env::temp_dir().join(format!("openboard-search-inc-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&root).unwrap();
        let src = root.join("Budget-Report.pdf");
        std::fs::write(&src, b"%PDF-1.4").unwrap();

        let store = ProjectStore::open(root.join("OpenBoard.sqlite").to_string_lossy().into_owned()).unwrap();
        let project = store.create_project("Ops".into()).unwrap();
        let todo = store
            .lanes(project.id.clone())
            .unwrap()
            .into_iter()
            .find(|lane| lane.status == crate::model::TaskStatus::Todo)
            .unwrap();
        let label = store.create_label(project.id.clone(), "UrgentOps".into(), "red".into()).unwrap();

        // Warm index before mutations so every subsequent write exercises the incremental path.
        let t1 = store.create_task(todo.id.clone(), "Initial title".into(), false).unwrap();
        assert_eq!(store.search_tasks("initial".into(), 10).unwrap().len(), 1);

        // Create, edit, and label updates are immediately searchable.
        let t2 = store.create_task(todo.id.clone(), "Second task".into(), false).unwrap();
        assert_eq!(store.search_tasks("second".into(), 10).unwrap().len(), 1);

        let t2 = store.update_task(crate::model::TaskItem { notes: "deep nebula note".into(), ..t2 }).unwrap();
        assert_eq!(store.search_tasks("nebula".into(), 10).unwrap().len(), 1);

        let t2 = store.set_task_labels(t2.id.clone(), vec![label.id]).unwrap();
        assert_eq!(store.search_tasks("urgentops".into(), 10).unwrap().len(), 1);

        // Attach a file, archive (disappears from search), then restore (attachment still searchable!).
        store.add_attachment(t2.id.clone(), src.to_string_lossy().into_owned(), None).unwrap();
        assert_eq!(store.search_tasks("budget-report".into(), 10).unwrap().len(), 1);

        store.archive_task(t2.id.clone()).unwrap();
        assert!(store.search_tasks("budget-report".into(), 10).unwrap().is_empty());
        assert!(store.search_tasks("nebula".into(), 10).unwrap().is_empty());

        store.restore_task(t2.id.clone()).unwrap();
        assert_eq!(store.search_tasks("budget-report".into(), 10).unwrap().len(), 1);
        assert_eq!(store.search_tasks("nebula".into(), 10).unwrap().len(), 1);

        // Delete removes the task incrementally.
        store.delete_task(t1.id).unwrap();
        assert!(store.search_tasks("initial".into(), 10).unwrap().is_empty());

        drop(store);
        std::fs::remove_dir_all(&root).unwrap();
    }

    #[test]
    fn bloom_filter_matches_single_byte_and_multilingual_queries() {
        let store = ProjectStore::open(crate::store::IN_MEMORY.into()).unwrap();
        let project = store.create_project("Global".into()).unwrap();
        let todo = store
            .lanes(project.id.clone())
            .unwrap()
            .into_iter()
            .find(|lane| lane.status == crate::model::TaskStatus::Todo)
            .unwrap();

        let arabic = store.create_task(todo.id.clone(), "تحديث الواجهة".into(), false).unwrap();
        let cjk = store.create_task(todo.id.clone(), "性能优化".into(), false).unwrap();
        let polish = store.create_task(todo.id.clone(), "Żółć i źdźbło".into(), false).unwrap();
        let single = store.create_task(todo.id, "X marks spot".into(), false).unwrap();

        assert_eq!(store.search_tasks("الواجهة".into(), 10).unwrap()[0].id, arabic.id);
        assert_eq!(store.search_tasks("优化".into(), 10).unwrap()[0].id, cjk.id);
        assert_eq!(store.search_tasks("żółć".into(), 10).unwrap()[0].id, polish.id);
        assert_eq!(store.search_tasks("x".into(), 10).unwrap()[0].id, single.id);
    }
}
