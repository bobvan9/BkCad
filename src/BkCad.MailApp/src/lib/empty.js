/**
 * An empty mailbox for the desktop host before a mailbox account is set up:
 * the shell opens straight on an empty inbox instead of a setup screen. Reads
 * answer like a folder that does not exist yet, which the mailbox already
 * treats as empty; nothing here reaches the host.
 */
import { t } from './i18n.js';

export function createEmptyMailbox() {
  const mailPath = '/local/.mail';
  const objectsPath = `${mailPath}/objects`;
  const missing = (path) => Object.assign(new Error(`No such directory: ${path}`), {
    code: 'subject_does_not_exist',
  });
  const refused = () => new Error(t('No mailbox account was set up yet.'));

  const fs = {
    async readdir(path) { throw missing(path); },
    async read(path) { throw new Error(`No such file: ${path}`); },
    async stat(path) { throw missing(path); },
    async mkdir(path) { return { path }; },
    async write() { throw refused(); },
    async move() { throw refused(); },
    async delete() { throw refused(); },
  };

  return { fs, mailPath, objectsPath };
}
