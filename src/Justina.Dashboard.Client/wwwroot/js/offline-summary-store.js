(function (global) {
  'use strict';

  const FORMAT = 'justina-offline-summary';
  const VERSION = 1;
  const ITERATIONS = 600000;
  const STORE_NAME = 'summaries';
  const encoder = new TextEncoder();
  const decoder = new TextDecoder();
  const databasePrefix = `justina-offline-summaries-v1-${encodeURIComponent(global.location.origin)}-`;

  let databaseName = null;
  let secret = null;
  let generation = 0;
  let derivedKeys = new Map();

  function invalidSecret() {
    return new Error('Use at least 20 characters with at least 3 types: lowercase, uppercase, numbers, or symbols.');
  }

  function isStrongSecret(value) {
    if (typeof value !== 'string') return false;
    const codePointLength = Array.from(value).length;
    if (codePointLength < 20 || codePointLength > 1024) return false;
    const characterClasses = [/\p{Ll}/u, /\p{Lu}/u, /\p{N}/u, /[^\p{L}\p{N}\s]/u]
      .filter(pattern => pattern.test(value)).length;
    return characterClasses >= 3 && !/(.)\1{5,}/u.test(value);
  }

  function assertCurrent(expectedGeneration) {
    if (secret === null || expectedGeneration !== generation) {
      throw invalidSecret();
    }
  }

  function toBase64(bytes) {
    let binary = '';
    for (const byte of bytes) binary += String.fromCharCode(byte);
    return global.btoa(binary);
  }

  function fromBase64(value) {
    const binary = global.atob(value);
    return Uint8Array.from(binary, character => character.charCodeAt(0));
  }

  function randomBytes(length) {
    const bytes = new Uint8Array(length);
    global.crypto.getRandomValues(bytes);
    return bytes;
  }

  function openDatabase() {
    return new Promise((resolve, reject) => {
      if (!databaseName) {
        reject(new Error('An offline summary user namespace is required.'));
        return;
      }
      let request;
      try {
        request = global.indexedDB.open(databaseName, VERSION);
      } catch {
        reject(new Error('Offline summary storage is unavailable.'));
        return;
      }

      request.onupgradeneeded = () => {
        const database = request.result;
        if (!database.objectStoreNames.contains(STORE_NAME)) {
          database.createObjectStore(STORE_NAME, { keyPath: 'key' });
        }
      };
      request.onsuccess = () => resolve(request.result);
      request.onerror = () => reject(new Error('Offline summary storage is unavailable.'));
      request.onblocked = () => reject(new Error('Offline summary storage is unavailable.'));
    });
  }

  async function withTransaction(mode, action) {
    const database = await openDatabase();
    return new Promise((resolve, reject) => {
      let transaction;
      try {
        transaction = database.transaction(STORE_NAME, mode);
        const objectStore = transaction.objectStore(STORE_NAME);
        let result;
        action(objectStore, value => { result = value; });
        transaction.oncomplete = () => resolve(result);
        transaction.onerror = () => reject(new Error('Offline summary storage operation failed.'));
        transaction.onabort = () => reject(new Error('Offline summary storage operation failed.'));
      } catch {
        reject(new Error('Offline summary storage operation failed.'));
      } finally {
        if (transaction) {
          transaction.addEventListener('complete', () => database.close(), { once: true });
          transaction.addEventListener('error', () => database.close(), { once: true });
          transaction.addEventListener('abort', () => database.close(), { once: true });
        } else {
          database.close();
        }
      }
    });
  }

  async function readEnvelope(localAlias) {
    return withTransaction('readonly', (objectStore, setResult) => {
      const request = objectStore.get(localAlias);
      request.onsuccess = () => setResult(request.result ?? null);
    });
  }

  function eligiblePayload(summary) {
    if (!summary || typeof summary !== 'object' || Array.isArray(summary)) {
      throw new Error('Invalid offline summary.');
    }

    const text = (value, maximumLength) =>
      typeof value === 'string' && value.length > 0 && value.length <= maximumLength ? value : null;
    const localAlias = text(summary.localAlias, 128);
    const stage = text(summary.stage, 64);
    const status = text(summary.status, 64);
    const syncedAt = text(summary.syncedAt, 64);
    const expiresAt = text(summary.expiresAt, 64);
    const permissionsVersion = text(summary.permissionsVersion, 256);
    const pendingCount = summary.pendingCount;

    if (!localAlias || !stage || !status || !syncedAt || !expiresAt || !permissionsVersion ||
        !Number.isSafeInteger(pendingCount) || pendingCount < 0 ||
        Number.isNaN(Date.parse(syncedAt)) || Number.isNaN(Date.parse(expiresAt))) {
      throw new Error('Invalid offline summary.');
    }

    return { localAlias, stage, status, pendingCount, syncedAt, expiresAt, permissionsVersion };
  }

  async function getKey(salt, expectedGeneration) {
    assertCurrent(expectedGeneration);
    const cacheKey = toBase64(salt);
    let keyPromise = derivedKeys.get(cacheKey);
    if (!keyPromise) {
      const material = await global.crypto.subtle.importKey(
        'raw', encoder.encode(secret), 'PBKDF2', false, ['deriveKey']);
      assertCurrent(expectedGeneration);
      keyPromise = global.crypto.subtle.deriveKey(
        { name: 'PBKDF2', salt, iterations: ITERATIONS, hash: 'SHA-256' },
        material,
        { name: 'AES-GCM', length: 256 },
        false,
        ['encrypt', 'decrypt']);
      derivedKeys.set(cacheKey, keyPromise);
    }

    const key = await keyPromise;
    assertCurrent(expectedGeneration);
    return key;
  }

  function assertEnvelope(envelope, localAlias) {
    return envelope &&
      envelope.key === localAlias &&
      envelope.format === FORMAT &&
      envelope.version === VERSION &&
      envelope.kdf === 'PBKDF2-HMAC-SHA-256' &&
      envelope.iterations === ITERATIONS &&
      typeof envelope.salt === 'string' &&
      typeof envelope.iv === 'string' &&
      typeof envelope.ciphertext === 'string' &&
      typeof envelope.createdAt === 'string';
  }

  const store = {
    objectStoreName: STORE_NAME,

    get databaseName() {
      return databaseName;
    },

    async setUserNamespace(userIdentifier) {
      if (typeof userIdentifier !== 'string' || userIdentifier.trim().length < 1 || userIdentifier.length > 256) {
        throw new Error('An offline summary user namespace is required.');
      }
      const bytes = await global.crypto.subtle.digest(
        'SHA-256', encoder.encode(`${global.location.origin}\u0000${userIdentifier}`));
      databaseName = `${databasePrefix}${Array.from(new Uint8Array(bytes), byte => byte.toString(16).padStart(2, '0')).join('')}`;
      return databaseName;
    },

    setSecret(value) {
      if (!isStrongSecret(value)) {
        throw invalidSecret();
      }
      generation += 1;
      secret = value;
      derivedKeys.clear();
    },

    lock() {
      generation += 1;
      secret = null;
      derivedKeys.clear();
    },

    async put(summary, metadata = {}) {
      const expectedGeneration = generation;
      try {
        assertCurrent(expectedGeneration);
        const payload = eligiblePayload({ ...summary, ...metadata });
        const salt = randomBytes(16);
        const iv = randomBytes(12);
        const key = await getKey(salt, expectedGeneration);
        const encrypted = await global.crypto.subtle.encrypt(
          { name: 'AES-GCM', iv }, key, encoder.encode(JSON.stringify(payload)));
        assertCurrent(expectedGeneration);

        const envelope = {
          key: payload.localAlias,
          format: FORMAT,
          version: VERSION,
          kdf: 'PBKDF2-HMAC-SHA-256',
          iterations: ITERATIONS,
          salt: toBase64(salt),
          iv: toBase64(iv),
          ciphertext: toBase64(new Uint8Array(encrypted)),
          createdAt: new Date().toISOString()
        };
        await withTransaction('readwrite', objectStore => objectStore.put(envelope));
      } catch {
        throw new Error('Offline summary could not be saved.');
      }
    },

    async get(localAlias) {
      const expectedGeneration = generation;
      try {
        assertCurrent(expectedGeneration);
        if (typeof localAlias !== 'string' || localAlias.length < 1 || localAlias.length > 128) {
          throw new Error('Invalid offline summary key.');
        }
        const envelope = await readEnvelope(localAlias);
        assertCurrent(expectedGeneration);
        if (!envelope) return null;
        if (!assertEnvelope(envelope, localAlias)) throw new Error('Invalid envelope.');

        const key = await getKey(fromBase64(envelope.salt), expectedGeneration);
        const cleartext = await global.crypto.subtle.decrypt(
          { name: 'AES-GCM', iv: fromBase64(envelope.iv) },
          key,
          fromBase64(envelope.ciphertext));
        assertCurrent(expectedGeneration);
        const payload = JSON.parse(decoder.decode(cleartext));
        if (payload.localAlias !== localAlias) throw new Error('Invalid payload.');
        return eligiblePayload(payload);
      } catch {
        throw new Error('Unable to decrypt offline summary.');
      }
    },

    async remove(localAlias) {
      try {
        await withTransaction('readwrite', objectStore => objectStore.delete(localAlias));
      } catch {
        throw new Error('Offline summary could not be removed.');
      }
    },

    async clear() {
      this.lock();
      await new Promise((resolve, reject) => {
        let request;
        try {
          request = global.indexedDB.deleteDatabase(databaseName);
        } catch {
          reject(new Error('Offline summaries could not be cleared.'));
          return;
        }
        request.onsuccess = () => resolve();
        request.onerror = () => reject(new Error('Offline summaries could not be cleared.'));
        request.onblocked = () => reject(new Error('Offline summaries could not be cleared.'));
      });
    }
  };

  global.JustinaOfflineSummaryStore = store;
})(globalThis);
