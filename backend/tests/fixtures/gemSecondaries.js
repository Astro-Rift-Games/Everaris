'use strict';

// Doc 25 section 5, written out by hand from the design tables (sections 8 and 9), never derived from the production config:
// offensive primary -> offensive or utility; defensive primary -> defensive or utility; utility primary -> utility only. In catalog order.
const DEFENSIVE = ['FORTITUDE', 'PHYSICAL_PROTECTION', 'MAGIC_PROTECTION', 'GUARDIAN'];
const UTILITY = ['ENERGY', 'MANA', 'AGILITY', 'FOCUS'];
const without = (types, type) => types.filter(candidate => candidate !== type);

const COMPATIBLE_SECONDARIES = Object.freeze({
  SWIFTNESS: { conventional: UTILITY, special: ['RECOVERY'] },
  ...Object.fromEntries(DEFENSIVE.map(type => [type, { conventional: [...without(DEFENSIVE, type), ...UTILITY], special: ['STABILITY', 'HEALING', 'RECOVERY'] }])),
  ...Object.fromEntries(UTILITY.map(type => [type, { conventional: without(UTILITY, type), special: ['RECOVERY'] }]))
});

module.exports = { COMPATIBLE_SECONDARIES };
