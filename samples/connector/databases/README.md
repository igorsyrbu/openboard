# Sync tasks with Notion or Max

Each provider runs as a separate program. Install Python 3.10 or later. From the repository
root, package both connectors into a new folder.

```sh
python samples/connector/databases/package.py dist/database-connectors
```

## Connect a project

1. In Settings › Connectors, add the generated `max` or `notion` folder and review its
   permissions. A connector runs as your user and can access the network.
2. For Max, use a personal token from Settings › Connections and the default
   `https://max.wareed.io/mcp` endpoint or your trusted Max server. Select the workspace
   if needed. For Notion, share the database with an internal integration and enter
   its token. Give it read access and, for export, insert and update access.
   Save secrets in the credential fields and test the connection.
3. In Project Settings › Connectors, load choices and select a different database
   or data source for each project. Check the column names and direction below.
4. Enable the connector for the project and run it on a small test project first.
   Enable the global schedule for automatic runs every 15 minutes while OpenBoard
   or `openboard connector serve` is running. Check the run log after the first sync.

## Choose the direction before running

- **Import** (default) creates tasks and updates linked fields from the database.
- **Export** sends existing project tasks and overwrites mapped database fields.
- **Two-way** creates items on either side and compares each linked field with its
  last synced value. Independent edits merge. If both copies of a field changed,
  choose **Keep OpenBoard** or **Keep database** in Settings and run again.
  The connector checks that the values still match the question before applying it.

For Export or Two-way, create a dedicated text column such as `OpenBoard ID` and
enter its name in the ID field. Leave the values to the connector. These markers
help recover interrupted creates. Matching titles alone never join existing records.
Start with one side empty to avoid duplicates.

**Sync reversible archives** is off by default. Enable it to propagate archive and
restore operations on linked items in the selected direction. No permanent deletion
is requested. Disconnecting a link leaves the remote record in place.

## Map fields

Titles always sync, and a row without a title is skipped until it has one. Optional mappings use exact column names. Missing columns are
skipped. Use a different column for each field.

| Field | Database property |
| --- | --- |
| Status | Status, select or text. Defaults map Not started, In progress and Done to todo, doing and done. Add backlog before exporting backlog items. Export needs one database value per board status. |
| Due date | Date column named Date in Max or Due in Notion |
| Notes | Text or rich text named Notes, exchanged as plain text |
| Labels | Multi-select, defaults to Tags in Max. Create matching labels in OpenBoard first. |
| Module | Text or select matching an existing module |
| Priority | Text or select with None, Low, Medium, High or Urgent |

Page bodies, binary attachments, formatting and embedded blocks are outside this mapping.
Local OpenBoard image references do not transfer the files to another device.
