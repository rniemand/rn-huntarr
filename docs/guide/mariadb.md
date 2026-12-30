# The database

[← Back to the README](../../README.md)

RnHuntarr keeps its data in a MariaDB database. The [quick start](../../README.md#quick-start) sets one up beside it, and then there is nothing
to do here. This page is for using a server you already have, for [moving over](#moving-over-from-sqlite) from version 0.2.345 or older, and for
[going back a version](#going-back-a-version).

## Using your own server

MariaDB 10.11 and 11.4 are tested; MySQL is not. Leave the `mariadb` service out of the compose file, and name your server in this variable:

| Variable | Value |
|---|---|
| `DB_CONNECTION_STRING` | e.g. `Server=192.168.1.10;Port=3306;Database=rnhuntarr;User=rnhuntarr;Password=secret` |

Give RnHuntarr a database of its own. It creates the database itself if its user may; otherwise create it first,
with the binary collation RnHuntarr needs (names and paths compare case-sensitively):

```sql
CREATE DATABASE rnhuntarr CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;
CREATE USER 'rnhuntarr'@'%' IDENTIFIED BY 'secret';
GRANT ALL PRIVILEGES ON rnhuntarr.* TO 'rnhuntarr'@'%';
```

- On start, RnHuntarr waits up to a minute for the server, then sets up the tables. The log shows `Using MariaDB …`.
- **`./config` is still needed**: the keys that keep you signed in, backups and logs live there.
- **If MariaDB goes away later** (a restart, an update), RnHuntarr keeps running, says that it can't reach its database,
  and carries on once it is back.
- The password in `DB_CONNECTION_STRING` is never logged.
- `DB_ENGINE`, which older versions needed, does nothing any more. You can remove it.

## Moving over from SQLite

Version 0.2.345 and older kept their data in a file, `./config/rn-huntarr.db`, unless you had set `DB_ENGINE=mariadb`. Newer versions don't read
that file. They stop, and the log says so, instead of starting empty. Version 0.2.345 can copy everything into MariaDB (settings, apps, accounts,
history, playlists):

1. Stop RnHuntarr, and make a copy of your `./config` folder.
2. In your compose file, add the `mariadb` service and the `depends_on` and `DB_CONNECTION_STRING` lines from the
   [quick start](../../README.md#quick-start), or name [your own server](#using-your-own-server).
3. For now, set the image to `niemandr/rn-huntarr:0.2.345` and add `DB_ENGINE=mariadb` under `environment`.
4. `docker compose up -d`, and wait until `docker compose logs rn-huntarr` shows `Using MariaDB …` and that the rows were copied. Sign in and check that
   everything is there.
5. Set the image back to `niemandr/rn-huntarr:latest`, remove `DB_ENGINE`, and run `docker compose pull && docker compose up -d`.
6. Make a new backup: those from before can't be restored directly any more.

If the copy fails, nothing is kept in MariaDB, the log says which table and why, and the next start tries again. A large library cache row may need
a bigger `max_allowed_packet` on the server (e.g. `--max-allowed-packet=64M`).

Newer versions never touch `rn-huntarr.db`, but 0.2.345 brings it up to date before it copies it, so a version older than that can only use your copy of
step 1. Once all is well you can delete it, with `rn-huntarr.db-wal` and `rn-huntarr.db-shm` if they are there. To start
empty instead of moving over, move it out of `./config`.

**Tried MariaDB before and went back to SQLite?** That database still holds the data of then, and RnHuntarr uses it instead of your newer file; the log
warns that `rn-huntarr.db` is not used. [Empty the database](#emptying-the-database) before step 4, and 0.2.345 copies the file into it.

### Backups from 0.2.345 or older

They hold an `rn-huntarr.db`, so they take the same way:

1. Stop RnHuntarr. In `./config`, move `rn-huntarr.db`, `rn-huntarr.db-wal` and `rn-huntarr.db-shm` away if they are there, then unzip the backup into it.
2. [Empty the database](#emptying-the-database). **This deletes what is in it now**, so make a backup first if you may want it back.
3. Go on with step 2 of [moving over](#moving-over-from-sqlite).

## Going back a version

An older version can't read a database that a newer one has changed.

If `./config` has a `restore-pending` folder, a restore isn't finished, and 0.2.345 would throw it away: first
[restore by hand](installation.md#restoring-by-hand) in the version you have now.

- **To 0.2.345**, right after the update to the first version without SQLite: set the image to `niemandr/rn-huntarr:0.2.345`, and set `DB_ENGINE=mariadb`
  **again**, or it starts on its old file. It can use the database as it is, but not restore the backups newer versions make.
- **After any other update**: RnHuntarr saved a `before-update-to-….zip` in `./config/backups` if the update changed the database. Set the image to
  the version you had, and [restore that backup by hand](installation.md#restoring-by-hand). When there is no such file, setting the image is enough.
- **To 0.2.345 after later updates**: first go back to 0.2.346 as above, then to 0.2.345.

## Emptying the database

Stop RnHuntarr first. **This deletes everything RnHuntarr has stored**; it makes the database again when it starts.

```sh
docker compose stop rn-huntarr
docker compose up -d mariadb
docker compose exec mariadb mariadb -u rnhuntarr -p -e "DROP DATABASE rnhuntarr"
```

It asks for the password in `DB_CONNECTION_STRING`. On your own server, run `DROP DATABASE rnhuntarr;` there, and create it again
as [above](#using-your-own-server) if RnHuntarr's user may not.
