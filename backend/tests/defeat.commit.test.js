// tests/defeat.commit.test.js
//
// Unit tests for DefeatCommitService.
// Uses node:test + node:assert. No real MongoDB — Character and AuthoritativeExtractionResult are monkey-patched.

'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const Character = require('../src/models/Character');
const AuthoritativeExtractionResult = require('../src/models/AuthoritativeExtractionResult');
const DefeatCommitService = require('../src/services/DefeatCommitService');

function makeCharacter(overrides = {}) {
  const doc = {
    accountId: 'acc123',
    level: 1,
    experience: 0,
    lastAppliedProgressionResultSequence: 0,
    lastProgressionReceipt: null,
    appliedProgressionReceipts: [],
    characterAttributes: {
      vitality: 5, resistance: 5, strength: 5,
      dexterity: 5, intelligence: 5, luck: 5,
      availablePoints: 10,
    },
    inventory: {
      stash: [],
      loadout: [],
      preparedEquipment: { weaponSlot1: '', weaponSlot2: '', offHand1: '', offHand2: '', helmet: '', armor: '', gloves: '', boots: '' },
      pendingReservation: { reservationId: 'res-1', items: [{ lootId: 'sword-1', amount: 1 }] },
      appliedExtractionReceipts: [],
    },
    revision: 1,
    ...overrides,
  };
  doc.markModified = () => {};
  doc.save = async function () { return this; };
  return doc;
}

test('DefeatCommitService.commit', async (t) => {
  const originalFindOne = Character.findOne;
  const originalAuthFindOne = AuthoritativeExtractionResult.findOne;
  const originalAuthFindOneAndUpdate = AuthoritativeExtractionResult.findOneAndUpdate;
  const originalFindOneAndUpdate = Character.findOneAndUpdate;

  t.afterEach(() => {
    Character.findOne = originalFindOne;
    AuthoritativeExtractionResult.findOne = originalAuthFindOne;
    AuthoritativeExtractionResult.findOneAndUpdate = originalAuthFindOneAndUpdate;
    Character.findOneAndUpdate = originalFindOneAndUpdate;
  });

  t.beforeEach(() => {
    AuthoritativeExtractionResult.findOne = async () => ({
      _id: 'auth123',
      raidId: 'raid-1',
      accountId: 'acc123',
      items: [],
      experienceGranted: 500,
      consumed: false,
      resultSequence: 1
    });

    AuthoritativeExtractionResult.findOneAndUpdate = async (query, update, options) => ({
      _id: 'auth123',
      raidId: 'raid-1',
      accountId: 'acc123',
      items: [],
      experienceGranted: 500,
      consumed: true
    });

    Character.findOneAndUpdate = async (query, update, options) => {
      const char = await Character.findOne(query);
      if (!char) return null;
      if (query.revision !== undefined && query.revision !== char.revision) return null;

      const notMatch = query['appliedProgressionReceipts']?.$not?.$elemMatch;
      if (notMatch) {
        const { raidId, resultSequence } = notMatch;
        const exists = (char.appliedProgressionReceipts || []).some(
          r => r.raidId === raidId && r.resultSequence === resultSequence
        );
        if (exists) return null;
      }

      if (update.$set) {
        Object.assign(char, update.$set);
      }
      if (update.$unset) {
        for (const k of Object.keys(update.$unset)) {
          if (k.startsWith('inventory.')) {
            const sub = k.split('.')[1];
            delete char.inventory[sub];
          } else {
            delete char[k];
          }
        }
      }
      if (update.$push?.appliedProgressionReceipts?.$each) {
        char.appliedProgressionReceipts = char.appliedProgressionReceipts || [];
        char.appliedProgressionReceipts.push(...update.$push.appliedProgressionReceipts.$each);
      }
      if (update.$inc?.revision) {
        char.revision = (char.revision || 0) + update.$inc.revision;
      }
      return char;
    };
  });

  await t.test('three lost revision races preserve competing spends and release the claim', async () => {
    const stored = makeCharacter();
    const plain = char => structuredClone({ ...char, markModified: undefined, save: undefined });
    let writes = 0;
    let consumed = false;
    Character.findOne = async () => plain(stored);
    AuthoritativeExtractionResult.findOneAndUpdate = async (_query, update) => {
      consumed = update.$set.consumed;
      return { consumed };
    };
    Character.findOneAndUpdate = async query => {
      assert.equal(consumed, true, 'claim stays held across retries');
      assert.equal(query.revision, stored.revision);
      writes++;
      stored.characterAttributes.availablePoints--;
      stored.characterAttributes.strength++;
      stored.revision++;
      return null;
    };
    const before = plain(stored);
    await assert.rejects(DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 }),
      err => err.statusCode === 409 && err.errorCode === 'CONCURRENT_MUTATION');
    assert.equal(writes, 3);
    before.characterAttributes.availablePoints -= 3;
    before.characterAttributes.strength += 3;
    before.revision += 3;
    assert.deepEqual(plain(stored), before);
    assert.equal(consumed, false);
  });

  for (const rewards of [
    { items: [{ lootId: 'RES_WITHERED_BONE', amount: 1 }] },
    { items: [], preparedEquipment: { weaponSlot1: 'arming_sword' } },
    { items: [], preparedEquipment: { weaponSlot1: { lootId: 'arming_sword' } } }
  ]) {
    await t.test(`rejects extraction rewards as defeat: ${JSON.stringify(rewards)}`, async () => {
      const char = makeCharacter();
      const before = structuredClone({ ...char, markModified: undefined, save: undefined });
      Character.findOne = async () => char;
      AuthoritativeExtractionResult.findOne = async () => ({ ...rewards, resultSequence: 1 });
      AuthoritativeExtractionResult.findOneAndUpdate = async () => assert.fail('must not claim result');
      await assert.rejects(DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 }),
        err => err.statusCode === 422 && err.errorCode === 'NO_AUTHORITATIVE_RESULT');
      assert.deepEqual({ ...char, markModified: undefined, save: undefined }, before);
    });
  }

  await t.test('rejects a sequence different from the published defeat sequence without writing', async () => {
    const char = makeCharacter();
    const before = structuredClone({ ...char, markModified: undefined, save: undefined });
    Character.findOne = async () => char;
    AuthoritativeExtractionResult.findOne = async () => ({ items: [], resultSequence: 7, experienceGranted: 50 });
    AuthoritativeExtractionResult.findOneAndUpdate = async () => assert.fail('must not claim result');
    await assert.rejects(DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 99 }),
      err => err.statusCode === 422 && err.errorCode === 'NO_AUTHORITATIVE_RESULT');
    assert.deepEqual({ ...char, markModified: undefined, save: undefined }, before);
  });

  await t.test('persists published sequence and preserves empty-equipment defeat', async () => {
    const char = makeCharacter();
    Character.findOne = async () => char;
    AuthoritativeExtractionResult.findOne = async () => ({ items: [], preparedEquipment: { weaponSlot1: null, armor: '' }, resultSequence: 7, experienceGranted: 50 });
    await DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 7 });
    assert.equal(char.lastAppliedProgressionResultSequence, 7);
    assert.equal(char.lastProgressionReceipt.resultSequence, 7);
    assert.equal(char.appliedProgressionReceipts[0].resultSequence, 7);
    assert.equal(char.revision, 2);
  });

  await t.test('throws 404 if character does not exist', async () => {
    Character.findOne = async () => null;
    await assert.rejects(
      () => DefeatCommitService.commit('acc_unknown', { raidId: 'raid-1', resultSequence: 1 }),
      (err) => err.statusCode === 404 && err.errorCode === 'CHARACTER_NOT_FOUND'
    );
  });

  await t.test('throws 422 if no AuthoritativeExtractionResult is found', async () => {
    Character.findOne = async () => makeCharacter();
    AuthoritativeExtractionResult.findOne = async () => null;

    await assert.rejects(
      () => DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 }),
      (err) => err.statusCode === 422 && err.errorCode === 'NO_AUTHORITATIVE_RESULT'
    );
  });

  await t.test('throws 409 if AuthoritativeExtractionResult was already marked consumed', async () => {
    Character.findOne = async () => makeCharacter();
    AuthoritativeExtractionResult.findOne = async () => ({
      raidId: 'raid-1',
      experienceGranted: 500,
      consumed: true
    });

    await assert.rejects(
      () => DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 }),
      (err) => err.statusCode === 409 && err.errorCode === 'RESULT_ALREADY_CONSUMED'
    );
  });

  for (const consumed of [false, true]) {
    await t.test(`receipt polling stays bounded and does not accept an unrelated receipt (consumed snapshot: ${consumed})`, async () => {
      const char = makeCharacter({ appliedProgressionReceipts: [{ raidId: 'raid-other', resultSequence: 1 }] });
      const before = { ...char, markModified: undefined, save: undefined };
      const snapshot = structuredClone(before);
      let reads = 0;
      let claims = 0;
      Character.findOne = async () => { reads++; return char; };
      Character.findOneAndUpdate = async () => assert.fail('duplicate must not write character');
      AuthoritativeExtractionResult.findOne = async () => ({ raidId: 'raid-1', items: [], resultSequence: 1, consumed });
      AuthoritativeExtractionResult.findOneAndUpdate = async () => { claims++; return null; };
      await assert.rejects(DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 }), err => {
        assert.equal(err.statusCode, 409);
        assert.equal(err.errorCode, 'RESULT_ALREADY_CONSUMED');
        assert.equal(err.message, consumed
          ? 'This authoritative result has already been consumed and cannot be claimed again.'
          : 'This authoritative result has already been consumed.');
        return true;
      });
      assert.equal(reads, 12, 'initial read plus eleven bounded receipt reads');
      assert.equal(claims, consumed ? 0 : 1, 'never release or reacquire a held claim');
      assert.deepEqual({ ...char, markModified: undefined, save: undefined }, snapshot);
    });
  }

  await t.test('applies defeat progression, clears reservation, and saves progression receipt', async () => {
    const char = makeCharacter({
      level: 1,
      experience: 0,
      characterAttributes: { vitality: 5, resistance: 5, strength: 5, dexterity: 5, intelligence: 5, luck: 5, availablePoints: 10 }
    });
    char.inventory.pendingReservation.admittedAt = new Date();
    Character.findOne = async () => char;

    const result = await DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 });

    assert.equal(result.alreadySecured, false);
    assert.ok(result.level >= 1);
    assert.ok(result.experience >= 0);
    assert.ok(result.characterAttributes.availablePoints >= 10);
    assert.equal(char.lastAppliedProgressionResultSequence, 1);
    assert.equal(char.lastProgressionReceipt.raidId, 'raid-1');
    assert.equal(char.lastProgressionReceipt.resultSequence, 1);
    assert.equal(char.lastProgressionReceipt.consolidatedExperience, 500);
    assert.equal(char.inventory.pendingReservation, undefined);
  });

  // FIX-19: a defeat consumes only the reservation its raid admitted, never a newer one.
  const boundDefeat = (reservationId) => {
    const result = { _id: 'auth123', raidId: 'raid-1', accountId: 'acc123', items: [], resultSequence: 1, experienceGranted: 500, reservationId };
    AuthoritativeExtractionResult.findOne = async () => ({ ...result, consumed: false });
    AuthoritativeExtractionResult.findOneAndUpdate = async () => ({ ...result, consumed: true });
  };
  const reservation = (reservationId, admittedAt) => ({ reservationId, admittedAt, raidId: 'raid-2',
    items: [{ lootId: 'arming_sword', amount: 1 }], preparedEquipment: { weaponSlot1: 'arming_sword' } });

  await t.test('bound defeat clears the admitted reservation it belongs to', async () => {
    boundDefeat('res-1');
    const char = makeCharacter();
    char.inventory.pendingReservation = reservation('res-1', new Date());
    Character.findOne = async () => char;
    await DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 });
    assert.equal(char.inventory.pendingReservation, undefined);
  });

  await t.test('bound defeat clears its own reservation even when admission was never recorded', async () => {
    boundDefeat('res-1');
    const char = makeCharacter();
    char.inventory.pendingReservation = reservation('res-1', null);
    Character.findOne = async () => char;
    await DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 });
    assert.equal(char.inventory.pendingReservation, undefined);
  });

  for (const admittedAt of [null, new Date()]) {
    await t.test(`bound defeat keeps a newer ${admittedAt ? 'admitted' : 'unadmitted'} reservation and its items`, async () => {
      boundDefeat('res-old');
      const char = makeCharacter();
      char.inventory.pendingReservation = reservation('res-new', admittedAt);
      const kept = structuredClone(char.inventory.pendingReservation);
      Character.findOne = async () => char;
      const result = await DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 });
      assert.equal(result.alreadySecured, false);
      assert.equal(char.lastProgressionReceipt.reservationId, 'res-old');
      assert.deepEqual(char.inventory.pendingReservation, kept);
    });
  }

  await t.test('unbound defeat keeps an unadmitted reservation, which no raid can have produced', async () => {
    const char = makeCharacter();
    char.inventory.pendingReservation = reservation('res-new', null);
    const kept = structuredClone(char.inventory.pendingReservation);
    Character.findOne = async () => char;
    await DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 });
    assert.equal(char.lastProgressionReceipt.consolidatedExperience, 500);
    assert.deepEqual(char.inventory.pendingReservation, kept);
  });

  await t.test('unbound defeat keeps an admitted reservation bound to another raid', async () => {
    const char = makeCharacter();
    char.inventory.pendingReservation = reservation('res-new', new Date());
    const kept = structuredClone(char.inventory.pendingReservation);
    Character.findOne = async () => char;
    await DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 });
    assert.deepEqual(char.inventory.pendingReservation, kept);
  });

  await t.test('idempotent replay of same (raidId, resultSequence) returns alreadySecured: true without mutating', async () => {
    const char = makeCharacter({
      level: 2,
      experience: 100,
      lastAppliedProgressionResultSequence: 1,
      appliedProgressionReceipts: [
        { raidId: 'raid-1', resultSequence: 1, consolidatedExperience: 500, resultingLevel: 2 }
      ],
      lastProgressionReceipt: { raidId: 'raid-1', resultSequence: 1, consolidatedExperience: 500, resultingLevel: 2 }
    });
    Character.findOne = async () => char;

    const result = await DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 1 });

    assert.equal(result.alreadySecured, true);
    assert.equal(result.level, 2);
    assert.equal(result.experience, 100);
  });

  await t.test('throws 409 if defeat progression for this raid was already applied with a different sequence', async () => {
    const char = makeCharacter({
      appliedProgressionReceipts: [
        { raidId: 'raid-1', resultSequence: 1, consolidatedExperience: 500, resultingLevel: 2 }
      ]
    });
    Character.findOne = async () => char;

    await assert.rejects(
      () => DefeatCommitService.commit('acc123', { raidId: 'raid-1', resultSequence: 2 }),
      (err) => err.statusCode === 409 && err.errorCode === 'RESULT_ALREADY_CONSUMED'
    );
  });
});
