import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import {
  parseReminderList, reminderRuleEnabled, reminderRules, reminderRulesKey,
  hasReminderRules, rulesNeedBody, rulesNeedRecipientAddresses, matchesReminder,
  normalizeReminderEndHandling, normalizeReminderReadSeconds, normalizeReminderWithinDays,
  isWithinReminderPeriod, reminderHandled,
  isReminderScopePath, isReminderScopeFolder,
} from '../src/lib/reminders.js';
import { createSearchIndex } from '../src/lib/search.js';
import { memoryStorage } from '../src/lib/readstate.js';
import { createSettings } from '../src/lib/settings.js';
import { createHostSettings } from '../src/lib/hostprefs.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { renderApp } from '../src/ui/app.js';

/**
 * Priority reminders: a sender, keyword or recipient-position rule puts an
 * unreplied message in the scrolling banner beside the search box, and it
 * stays there until the message is handled.
 */

const settle = (ms = 120) => new Promise((resolve) => setTimeout(resolve, ms));

const waitFor = async (predicate, timeout = 2000) => {
  const started = Date.now();
  for (;;) {
    const value = predicate();
    if (value) return value;
    if (Date.now() - started >= timeout) return predicate();
    await settle(20);
  }
};

describe('reminder rules', () => {
  it('parses comma, semicolon and line separated lists without duplicates', () => {
    expect(parseReminderList(
      ' Alice@Example.com，bob@example.com; alice@example.com\n\n  Carol  ',
    )).toEqual(['Alice@Example.com', 'bob@example.com', 'Carol']);
    expect(parseReminderList(' , ， ; \r\n ')).toEqual([]);
    expect(parseReminderList(null)).toEqual([]);
  });

  it('limits reminder scope to the inbox and the 规则收件箱 folder tree', () => {
    expect(isReminderScopePath('规则收件箱')).toBe(true);
    expect(isReminderScopePath('/规则收件箱/')).toBe(true);
    expect(isReminderScopePath('规则收件箱/ally')).toBe(true);
    expect(isReminderScopePath('规则收件箱\\Christina\\')).toBe(true);
    expect(isReminderScopePath('规则收件箱2')).toBe(false);
    expect(isReminderScopePath('Archive/规则收件箱')).toBe(false);
    expect(isReminderScopeFolder({ path: '规则收件箱', label: '规则收件箱' })).toBe(true);
    expect(isReminderScopeFolder({ path: '规则收件箱/mike', label: 'mike', depth: 1 })).toBe(true);
    expect(isReminderScopeFolder({ path: 'Archive', label: 'Archive' })).toBe(false);
  });

  it('reads settings defensively and normalizes values for matching', () => {
    const storage = memoryStorage();
    const settings = createSettings('reminder-rules', storage);
    settings.set('remindRecipientFirst', true);
    settings.set('remindRecipientSecond', false);
    settings.set('remindRecipientLater', true);
    settings.set('remindSubjectKeywords', ' Invoice，URGENT\ninvoice');
    settings.set('remindBodyKeywords', 'Zephyr；body');
    settings.set('remindSenderAddressKeywords', 'Alice <Alice@Example.com>, BOB@example.com, alice <alice@example.com>');
    settings.set('remindRecipientAddressKeywords', ' Team@Example.com，other@example.com ');
    const expected = {
      recipientFirst: true,
      recipientSecond: false,
      recipientLater: true,
      subjectKeywords: ['invoice', 'urgent'],
      bodyKeywords: ['zephyr', 'body'],
      senderAddressKeywords: ['alice <alice@example.com>', 'bob@example.com'],
      recipientAddressKeywords: ['team@example.com', 'other@example.com'],
      endReply: true,
      endRead: false,
      endDeleted: true,
      readSeconds: 10,
      withinDays: 30,
    };
    expect(reminderRules(settings)).toEqual(expected);
    expect(reminderRuleEnabled(undefined, 'a@example.com')).toBe(true);
    expect(reminderRuleEnabled(false, 'a@example.com')).toBe(false);
    expect(reminderRuleEnabled(true, '')).toBe(true);
    expect(reminderRuleEnabled('yes', 'a@example.com')).toBe(true);
    expect(reminderRuleEnabled(undefined, ' ')).toBe(false);
    expect(reminderRules({ remindSubjectKeywords: 'alpha', remindSubjectKeywordsEnabled: false }))
      .toMatchObject({ subjectKeywords: [] });
    expect(reminderRules({ remindBodyKeywords: 'alpha', remindBodyKeywordsEnabled: false }))
      .toMatchObject({ bodyKeywords: [] });
    expect(reminderRules({ remindSenderAddressKeywords: 'alpha', remindSenderAddressKeywordsEnabled: false }))
      .toMatchObject({ senderAddressKeywords: [] });
    expect(reminderRules({ remindRecipientAddressKeywords: 'alpha', remindRecipientAddressKeywordsEnabled: false }))
      .toMatchObject({ recipientAddressKeywords: [] });
    expect(reminderRules({ remindSubjectKeywords: '', remindSubjectKeywordsEnabled: true }))
      .toMatchObject({ subjectKeywords: [] });
    expect(reminderRules({ remindBodyKeywords: '', remindBodyKeywordsEnabled: true }))
      .toMatchObject({ bodyKeywords: [] });
    expect(reminderRules({ remindSenderAddressKeywords: '', remindSenderAddressKeywordsEnabled: true }))
      .toMatchObject({ senderAddressKeywords: [] });
    expect(reminderRules({ remindRecipientAddressKeywords: '', remindRecipientAddressKeywordsEnabled: true }))
      .toMatchObject({ recipientAddressKeywords: [] });

    settings.set('remindSenderAddressKeywordsEnabled', false);
    expect(reminderRules(settings)).toMatchObject({
      recipientFirst: true,
      recipientSecond: false,
      recipientLater: true,
      subjectKeywords: ['invoice', 'urgent'],
      bodyKeywords: ['zephyr', 'body'],
      senderAddressKeywords: [],
      recipientAddressKeywords: ['team@example.com', 'other@example.com'],
    });
    settings.set('remindSenderAddressKeywordsEnabled', true);
    settings.set('remindBodyKeywordsEnabled', false);
    expect(reminderRules(settings)).toMatchObject({
      senderAddressKeywords: ['alice <alice@example.com>', 'bob@example.com'],
      bodyKeywords: [],
    });
    settings.set('remindBodyKeywordsEnabled', true);
    settings.set('remindSubjectKeywordsEnabled', false);
    expect(reminderRules(settings)).toMatchObject({ subjectKeywords: [] });
    settings.set('remindSubjectKeywordsEnabled', true);
    settings.set('remindRecipientAddressKeywordsEnabled', false);
    expect(reminderRules(settings)).toMatchObject({ recipientAddressKeywords: [] });
    settings.set('remindRecipientAddressKeywordsEnabled', true);
    expect(reminderRules(settings)).toEqual(expected);

    // Pre-split settings still work: senders map to sender addresses and
    // keywords apply to both the subject and the body.
    expect(reminderRules({ remindSenders: ' Alpha ', remindKeywords: 'Zephyr' })).toEqual({
      recipientFirst: false,
      recipientSecond: false,
      recipientLater: false,
      subjectKeywords: ['zephyr'],
      bodyKeywords: ['zephyr'],
      senderAddressKeywords: ['alpha'],
      recipientAddressKeywords: [],
      endReply: true,
      endRead: false,
      endDeleted: true,
      readSeconds: 10,
      withinDays: 30,
    });
    expect(reminderRules({
      remindSenders: 'alpha', remindSendersEnabled: false,
      remindKeywords: 'Zephyr', remindKeywordsEnabled: false,
    })).toMatchObject({
      subjectKeywords: [],
      bodyKeywords: [],
      senderAddressKeywords: [],
    });
    expect(reminderRules({
      remindKeywords: 'legacy',
      remindSubjectKeywords: '',
      remindBodyKeywords: 'body',
      remindSenders: 'old@example.com',
      remindSenderAddressKeywords: 'mail@example.com',
    })).toMatchObject({
      subjectKeywords: [],
      bodyKeywords: ['body'],
      senderAddressKeywords: ['mail@example.com'],
    });
    expect(reminderRules({
      remindRecipient: 'yes', remindSubjectKeywords: 42, remindBodyKeywords: null,
      remindSenderAddressKeywords: false, remindRecipientAddressKeywords: {},
    })).toEqual({
      recipientFirst: false,
      recipientSecond: false,
      recipientLater: false,
      subjectKeywords: [],
      bodyKeywords: [],
      senderAddressKeywords: [],
      recipientAddressKeywords: [],
      endReply: true,
      endRead: false,
      endDeleted: true,
      readSeconds: 10,
      withinDays: 30,
    });
    expect(reminderRules({
      get: (name, fallback) => ({
        remindRecipientFirst: true,
        remindRecipientSecond: true,
        remindRecipientLater: false,
        remindSubjectKeywords: ' Alpha ',
        remindBodyKeywords: 'Zephyr',
      }[name] ?? fallback),
    })).toEqual({
      recipientFirst: true,
      recipientSecond: true,
      recipientLater: false,
      subjectKeywords: ['alpha'],
      bodyKeywords: ['zephyr'],
      senderAddressKeywords: [],
      recipientAddressKeywords: [],
      endReply: true,
      endRead: false,
      endDeleted: true,
      readSeconds: 10,
      withinDays: 30,
    });
    // The old single recipient flag maps to all three positions, while any
    // split field takes precedence over it.
    expect(reminderRules({ remindRecipient: true })).toMatchObject({
      recipientFirst: true, recipientSecond: true, recipientLater: true,
    });
    expect(reminderRules({ remindRecipient: false })).toMatchObject({
      recipientFirst: false, recipientSecond: false, recipientLater: false,
    });
    expect(reminderRules({ remindRecipient: true, remindRecipientFirst: true }))
      .toMatchObject({ recipientFirst: true, recipientSecond: false, recipientLater: false });
    expect(reminderRules({
      remindRecipient: true,
      remindRecipientFirst: false,
      remindRecipientSecond: true,
      remindRecipientLater: false,
    })).toMatchObject({ recipientFirst: false, recipientSecond: true, recipientLater: false });
    expect(reminderRules({ remindRecipientFirst: 'yes', remindRecipientLater: 1 }))
      .toMatchObject({ recipientFirst: false, recipientSecond: false, recipientLater: false });

    settings.set('remindEndMode', 'read');
    settings.set('remindReadSeconds', 25);
    expect(reminderRules(settings)).toMatchObject({
      endReply: false, endRead: true, endDeleted: true, readSeconds: 25,
    });
    expect(reminderRulesKey(reminderRules(settings))).toBe(reminderRulesKey({
      ...reminderRules(settings),
      endReply: true,
      endRead: false,
      endDeleted: false,
      readSeconds: 99,
    }));
    expect(reminderRules({ remindEndMode: 'read', remindReadSeconds: 600 }))
      .toMatchObject({ endReply: false, endRead: true, endDeleted: true, readSeconds: 600 });
    expect(reminderRules({ remindEndMode: 'bogus', remindReadSeconds: 0 }))
      .toMatchObject({ endReply: true, endRead: false, endDeleted: true, readSeconds: 10 });
    expect(reminderRules({ remindEndMode: 'reply', remindReadSeconds: 601 }))
      .toMatchObject({ endReply: true, endRead: false, endDeleted: true, readSeconds: 10 });
    expect(reminderRules({ remindEndMode: 'read', remindReadSeconds: 1.5 }))
      .toMatchObject({ endReply: false, endRead: true, endDeleted: true, readSeconds: 10 });

    // Explicit checkbox settings take precedence over the old single mode.
    expect(reminderRules({
      remindEndMode: 'reply',
      remindEndReply: true,
      remindEndRead: true,
      remindEndDeleted: true,
    })).toMatchObject({ endReply: true, endRead: true, endDeleted: true });
    expect(reminderRules({
      remindEndMode: 'read',
      remindEndReply: false,
      remindEndRead: true,
      remindEndDeleted: false,
    })).toMatchObject({ endReply: false, endRead: true, endDeleted: false });
    expect(reminderRules({
      remindEndReply: false, remindEndRead: false, remindEndDeleted: false,
    })).toMatchObject({ endReply: true, endRead: false, endDeleted: true });
    expect(reminderRules({ remindEndReply: false, remindEndRead: true, remindEndDeleted: false }))
      .toMatchObject({ endReply: false, endRead: true, endDeleted: false });
    expect(reminderRules({ remindEndReply: true, remindEndRead: false, remindEndDeleted: false }))
      .toMatchObject({ endReply: true, endRead: false, endDeleted: false });

    expect(normalizeReminderEndHandling()).toEqual({ reply: true, read: false, deleted: true });
    expect(normalizeReminderEndHandling({ reply: false, read: false, deleted: false }))
      .toEqual({ reply: true, read: false, deleted: true });
    expect(normalizeReminderEndHandling({ reply: true, read: true, deleted: true }))
      .toEqual({ reply: true, read: true, deleted: true });
    expect(normalizeReminderEndHandling({ reply: false, read: true, deleted: false }))
      .toEqual({ reply: false, read: true, deleted: false });

    const allMethods = { endReply: true, endRead: true, endDeleted: true };
    expect(reminderHandled(allMethods, { replied: true })).toBe(true);
    expect(reminderHandled(allMethods, { read: true })).toBe(true);
    expect(reminderHandled(allMethods, { deleted: true })).toBe(true);
    expect(reminderHandled(allMethods)).toBe(false);
    expect(reminderHandled({ endReply: true, endRead: true, endDeleted: false }, { replied: true })).toBe(true);
    expect(reminderHandled({ endReply: true, endRead: true, endDeleted: false }, { read: true })).toBe(true);
    expect(reminderHandled({ endReply: true, endRead: true, endDeleted: false }, { deleted: true })).toBe(false);
    expect(reminderHandled({ endReply: false, endRead: false, endDeleted: true }, { deleted: true })).toBe(true);
    expect(reminderHandled({ endReply: false, endRead: false, endDeleted: true }, { replied: true })).toBe(false);
    expect(reminderHandled({ endReply: false, endRead: false, endDeleted: true }, { read: true })).toBe(false);
    expect(reminderHandled({ endReply: true, endRead: false, endDeleted: false }, { replied: true })).toBe(true);
    expect(reminderHandled({ endReply: true, endRead: false, endDeleted: false }, { read: true })).toBe(false);
    expect(reminderHandled({ endReply: true, endRead: false, endDeleted: false }, { deleted: true })).toBe(false);
    expect(reminderHandled({ endReply: false, endRead: true, endDeleted: false }, { read: true })).toBe(true);
    expect(reminderHandled({ endReply: false, endRead: true, endDeleted: false }, { replied: true })).toBe(false);
    expect(reminderHandled({ endReply: false, endRead: false, endDeleted: false }, {
      replied: true, read: true, deleted: true,
    })).toBe(false);
    expect(normalizeReminderReadSeconds('30')).toBe(30);
    expect(normalizeReminderReadSeconds('')).toBe(10);
    expect(normalizeReminderWithinDays()).toBe(30);
    expect(normalizeReminderWithinDays('')).toBe(30);
    expect(normalizeReminderWithinDays('7')).toBe(7);
    expect(normalizeReminderWithinDays(3)).toBe(3);
    expect(normalizeReminderWithinDays(30)).toBe(30);
    expect(normalizeReminderWithinDays(14)).toBe(30);
    expect(normalizeReminderWithinDays(0)).toBe(30);
    settings.set('remindWithinDays', 7);
    expect(reminderRules(settings)).toMatchObject({ withinDays: 7 });
    settings.set('remindWithinDays', '3');
    expect(reminderRules(settings)).toMatchObject({ withinDays: 3 });
    settings.set('remindWithinDays', 14);
    expect(reminderRules(settings)).toMatchObject({ withinDays: 30 });
    settings.set('remindWithinDays', 30);

    const rules = reminderRules(settings);
    expect(hasReminderRules(rules)).toBe(true);
    expect(hasReminderRules(reminderRules({}))).toBe(false);
    expect(rulesNeedBody(rules)).toBe(true);
    expect(rulesNeedBody(reminderRules({ remindRecipientFirst: true, remindSubjectKeywords: 'alpha' }))).toBe(false);
    expect(rulesNeedRecipientAddresses(reminderRules({ remindRecipientFirst: true }))).toBe(true);
    expect(rulesNeedRecipientAddresses(reminderRules({ remindRecipientSecond: true }))).toBe(true);
    expect(rulesNeedRecipientAddresses(reminderRules({ remindRecipientLater: true }))).toBe(true);
    expect(rulesNeedRecipientAddresses(reminderRules({ remindRecipient: true }))).toBe(true);
    expect(rulesNeedRecipientAddresses(reminderRules({ remindRecipientAddressKeywords: 'a' }))).toBe(true);
    expect(rulesNeedRecipientAddresses(reminderRules({ remindSubjectKeywords: 'a' }))).toBe(false);
    expect(reminderRulesKey(rules)).not.toBe(reminderRulesKey(reminderRules({})));
    expect(reminderRulesKey(reminderRules({ remindRecipientFirst: true })))
      .not.toBe(reminderRulesKey(reminderRules({ remindRecipientSecond: true })));
    expect(reminderRulesKey(reminderRules({ remindRecipientSecond: true })))
      .not.toBe(reminderRulesKey(reminderRules({ remindRecipientLater: true })));
    expect(reminderRulesKey(reminderRules({ remindSubjectKeywords: 'a' })))
      .not.toBe(reminderRulesKey(reminderRules({ remindBodyKeywords: 'a' })));
    expect(reminderRulesKey(reminderRules({ remindSenderAddressKeywords: 'a' })))
      .not.toBe(reminderRulesKey(reminderRules({ remindRecipientAddressKeywords: 'a' })));
    expect(reminderRulesKey(reminderRules({ remindSubjectKeywords: 'a', remindWithinDays: 30 })))
      .not.toBe(reminderRulesKey(reminderRules({ remindSubjectKeywords: 'a', remindWithinDays: 7 })));
    expect(reminderRulesKey(reminderRules({ remindWithinDays: 7 })))
      .not.toBe(reminderRulesKey(reminderRules({ remindWithinDays: 3 })));
  });

  it('matches each independent rule and combines them with OR', () => {
    const ownAddresses = ['Sample@Puter.Email'];
    const message = {
      subject: 'Quarterly check-in',
      snippet: 'A short preview',
      bodyText: 'the full message',
      from: { name: 'Other Person', email: 'other@example.com' },
      to: [{ name: '', email: 'someone@else.example' }],
      cc: [{ name: '', email: 'SAMPLE@puter.email' }],
    };

    const firstRecipient = reminderRules({ remindRecipientFirst: true });
    const secondRecipient = reminderRules({ remindRecipientSecond: true });
    const laterRecipient = reminderRules({ remindRecipientLater: true });
    const firstMessage = {
      ...message,
      to: [{ name: '', email: 'sample@puter.email' }],
    };
    const secondMessage = {
      ...message,
      to: [
        { name: '', email: 'other@example.com' },
        { name: '', email: 'SAMPLE@puter.email' },
      ],
    };
    const laterMessage = {
      ...message,
      to: [
        { name: '', email: 'one@example.com' },
        { name: '', email: 'two@example.com' },
        { name: '', email: 'sample@puter.email' },
      ],
    };
    const unmatchedRecipient = {
      ...message,
      cc: [{ name: '', email: 'other@example.com' }],
      to: [
        { name: '', email: 'another@example.com' },
        { name: '', email: 'second@example.com' },
      ],
    };
    // Recipient positions only count the To list; a Cc-only mailbox never
    // matches these rules and Cc entries never shift To positions.
    expect(matchesReminder(message, firstRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(message, secondRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(message, laterRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(firstMessage, firstRecipient, { ownAddresses })).toBe(true);
    expect(matchesReminder(firstMessage, secondRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(firstMessage, laterRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(secondMessage, firstRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(secondMessage, secondRecipient, { ownAddresses })).toBe(true);
    expect(matchesReminder(secondMessage, laterRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(laterMessage, firstRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(laterMessage, secondRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(laterMessage, laterRecipient, { ownAddresses })).toBe(true);
    expect(matchesReminder(unmatchedRecipient, firstRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(unmatchedRecipient, secondRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(unmatchedRecipient, laterRecipient, { ownAddresses })).toBe(false);
    const legacyRecipient = reminderRules({ remindRecipient: true });
    expect(matchesReminder(message, legacyRecipient, { ownAddresses })).toBe(false);
    expect(matchesReminder(firstMessage, legacyRecipient, { ownAddresses })).toBe(true);
    expect(matchesReminder(secondMessage, legacyRecipient, { ownAddresses })).toBe(true);
    expect(matchesReminder(laterMessage, legacyRecipient, { ownAddresses })).toBe(true);
    expect(matchesReminder(unmatchedRecipient, legacyRecipient, { ownAddresses })).toBe(false);

    expect(matchesReminder(message, reminderRules({
      remindSenderAddressKeywords: 'OTHER PERSON, nobody@example.com',
    }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindSenderAddressKeywords: 'OTHER PERSON', remindSenderAddressKeywordsEnabled: false,
    }))).toBe(false);
    expect(matchesReminder(message, reminderRules({
      remindRecipient: false,
      remindSenderAddressKeywords: 'other@example.com',
      remindSenderAddressKeywordsEnabled: true,
      remindSubjectKeywords: 'absent',
      remindSubjectKeywordsEnabled: false,
      remindBodyKeywords: 'absent',
      remindBodyKeywordsEnabled: false,
    }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindSenderAddressKeywords: 'Other Person <other@example.com>',
    }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindSenderAddressKeywords: 'alpha@example.com',
    }))).toBe(false);
    expect(matchesReminder({
      ...message,
      unreadable: true,
      from: { name: 'Other Person', email: 'other@example.com' },
      subject: 'Other Person',
    }, reminderRules({ remindSenderAddressKeywords: 'other@example.com' }))).toBe(false);

    expect(matchesReminder(message, reminderRules({
      remindRecipientAddressKeywords: 'someone@else.example',
    }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindRecipientAddressKeywords: 'sample@puter.email',
    }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindRecipientAddressKeywords: 'other@example.com',
    }))).toBe(false);
    expect(matchesReminder(message, reminderRules({
      remindRecipientAddressKeywords: 'someone@else.example',
      remindRecipientAddressKeywordsEnabled: false,
    }))).toBe(false);

    expect(matchesReminder(message, reminderRules({ remindSubjectKeywords: 'CHECK-IN' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindSubjectKeywords: 'CHECK-IN', remindSubjectKeywordsEnabled: false,
    }))).toBe(false);
    expect(matchesReminder(message, reminderRules({ remindSubjectKeywords: 'short preview' }))).toBe(false);
    expect(matchesReminder(message, reminderRules({ remindSubjectKeywords: 'full message' }))).toBe(false);
    expect(matchesReminder(message, reminderRules({ remindSubjectKeywords: 'someone@else.example' }))).toBe(false);

    expect(matchesReminder(message, reminderRules({ remindBodyKeywords: 'CHECK-IN' }))).toBe(false);
    expect(matchesReminder(message, reminderRules({ remindBodyKeywords: 'short preview' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({ remindBodyKeywords: 'full message' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindBodyKeywords: 'full message', remindBodyKeywordsEnabled: false,
    }))).toBe(false);
    expect(matchesReminder(message, reminderRules({ remindBodyKeywords: 'someone@else.example' }))).toBe(false);

    // Legacy keyword/sender settings keep matching the same messages.
    expect(matchesReminder(message, reminderRules({ remindKeywords: 'CHECK-IN' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindKeywords: 'CHECK-IN', remindKeywordsEnabled: false,
    }))).toBe(false);
    expect(matchesReminder(message, reminderRules({ remindKeywords: 'short preview' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({ remindKeywords: 'full message' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({ remindKeywords: 'someone@else.example' }))).toBe(false);
    expect(matchesReminder(message, reminderRules({ remindSenders: 'other@example.com' }))).toBe(true);

    expect(matchesReminder(message, reminderRules({
      remindRecipient: false,
      remindSenderAddressKeywords: 'nobody',
      remindRecipientAddressKeywords: 'nobody@example.com',
      remindSubjectKeywords: 'absent',
      remindBodyKeywords: 'absent',
    }), { ownAddresses })).toBe(false);
    expect(matchesReminder(message, reminderRules({}), { ownAddresses })).toBe(false);
  });

  it('limits reminders to the selected time period and defaults to one month', () => {
    const now = new Date('2026-12-30T12:00:00Z');
    const ownAddresses = ['sample@puter.email'];
    const message = {
      subject: 'Urgent renewal',
      snippet: 'Please handle this',
      bodyText: 'The full message body',
      from: { name: 'Alice', email: 'alice@alpha.example' },
      to: [{ name: '', email: 'sample@puter.email' }],
      cc: [{ name: '', email: 'bob@other.example' }],
      date: new Date('2026-12-20T12:00:00Z'),
    };
    const allRules = {
      remindRecipientFirst: true,
      remindSubjectKeywords: 'urgent',
      remindBodyKeywords: 'handle',
      remindSenderAddressKeywords: 'alice@alpha.example',
      remindRecipientAddressKeywords: 'bob@other.example',
    };

    const defaultRules = reminderRules(allRules);
    expect(defaultRules.withinDays).toBe(30);
    expect(matchesReminder(message, defaultRules, { ownAddresses, now })).toBe(true);
    expect(matchesReminder(message, reminderRules({ ...allRules, remindWithinDays: 30 }), {
      ownAddresses, now,
    })).toBe(true);
    for (const key of Object.keys(allRules)) {
      const single = (withinDays) => reminderRules({ [key]: allRules[key], remindWithinDays: withinDays });
      expect(matchesReminder(message, single(30), { ownAddresses, now })).toBe(true);
      expect(matchesReminder(message, single(7), { ownAddresses, now })).toBe(false);
    }
    for (const withinDays of [7, 3]) {
      expect(matchesReminder(message, reminderRules({ ...allRules, remindWithinDays: withinDays }), {
        ownAddresses, now,
      })).toBe(false);
    }
    expect(matchesReminder(message, reminderRules({
      ...allRules, remindWithinDays: 7,
    }), { ownAddresses, now: new Date('2026-12-27T12:00:00Z') })).toBe(true);
    expect(matchesReminder(message, reminderRules({
      ...allRules, remindWithinDays: 3,
    }), { ownAddresses, now: new Date('2026-12-23T12:00:00Z') })).toBe(true);

    // Exact cut-off boundaries: the cut-off instant and anything newer match.
    const atCutoff = (days, withinDays) => matchesReminder({
      ...message,
      date: new Date(now.getTime() - days * 86_400_000),
    }, reminderRules({ remindSubjectKeywords: 'urgent', remindWithinDays: withinDays }), { now });
    expect(atCutoff(30, 30)).toBe(true);
    expect(atCutoff(30, 7)).toBe(false);
    expect(atCutoff(7, 7)).toBe(true);
    expect(atCutoff(7, 3)).toBe(false);
    expect(atCutoff(3, 3)).toBe(true);
    expect(matchesReminder({
      ...message,
      date: new Date(now.getTime() - 30 * 86_400_000 - 1),
    }, reminderRules({ remindSubjectKeywords: 'urgent', remindWithinDays: 30 }), { now })).toBe(false);
    expect(matchesReminder({
      ...message,
      date: new Date(now.getTime() - 3 * 86_400_000 - 1),
    }, reminderRules({ remindSubjectKeywords: 'urgent', remindWithinDays: 3 }), { now })).toBe(false);

    // Older messages also skip the recipient position and address rules.
    const oldMessage = { ...message, date: new Date('2026-11-01T12:00:00Z') };
    expect(matchesReminder(oldMessage, defaultRules, { ownAddresses, now })).toBe(false);
    expect(matchesReminder({ ...message, date: new Date('2026-12-27T06:00:00Z') }, defaultRules, {
      ownAddresses,
      now,
    })).toBe(true);

    // Messages without a Date header fall back to the folder day.
    const dayOnly = { ...message, date: undefined };
    const monthRule = reminderRules({ remindSubjectKeywords: 'urgent', remindWithinDays: 30 });
    const weekRule = reminderRules({ remindSubjectKeywords: 'urgent', remindWithinDays: 7 });
    expect(isWithinReminderPeriod({ ...dayOnly, day: '2026-11-30' }, monthRule, now)).toBe(true);
    expect(isWithinReminderPeriod({ ...dayOnly, day: '2026-11-29' }, monthRule, now)).toBe(false);
    expect(isWithinReminderPeriod({ ...dayOnly, day: '2026-12-23' }, weekRule, now)).toBe(true);
    expect(isWithinReminderPeriod({ ...dayOnly, day: '2026-12-22' }, weekRule, now)).toBe(false);

    // Messages with no date information at all keep matching.
    const { date, ...undated } = message;
    expect(matchesReminder(undated, reminderRules({
      remindSubjectKeywords: 'urgent', remindWithinDays: 3,
    }), { now })).toBe(true);
    expect(matchesReminder({ ...message, date: '2026-12-28T12:00:00Z' }, reminderRules({
      remindSubjectKeywords: 'urgent', remindWithinDays: 7,
    }), { now })).toBe(true);
  });

  it('keeps the Cc list in the search index while reading older cache entries', () => {
    const storage = memoryStorage();
    const index = createSearchIndex('reminder-cc', storage);
    index.add({
      name: 'current',
      from: { name: 'Alice', email: 'alice@example.com' },
      subject: 'Hello',
      snippet: '',
      to: [{ name: '', email: 'other@example.com' }],
      cc: [{ name: 'Me', email: 'me@example.com' }],
      date: new Date('2026-09-14T09:00:00Z'),
    });
    const current = { name: 'current', subject: 'Hello' };
    expect(index.hydrate(current)).toBe(true);
    expect(current.to).toEqual([{ name: '', email: 'other@example.com' }]);
    expect(current.cc).toEqual([{ name: 'Me', email: 'me@example.com' }]);

    storage.setItem('puter-mail:index:reminder-old', JSON.stringify({
      older: ['Alice', 'alice@example.com', '', 0, 0, null, null, null, 0, 'Older'],
    }));
    const olderIndex = createSearchIndex('reminder-old', storage);
    const older = { name: 'older', subject: 'Older' };
    expect(olderIndex.hydrate(older)).toBe(true);
    expect(older.cc).toBeUndefined();
  });
});

// -- the banner over the mailbox ------------------------------------------------

const FIXTURE_DATE = new Date(Date.now() - 2 * 86_400_000);
const DAY = FIXTURE_DATE.toISOString().slice(0, 10);
const FIXTURE_MODIFIED = Math.floor(FIXTURE_DATE.getTime() / 1000);
const OLD_DATE = new Date(Date.now() - 20 * 86_400_000);
const OLD_DAY = OLD_DATE.toISOString().slice(0, 10);
const OLD_MODIFIED = Math.floor(OLD_DATE.getTime() / 1000);
const WEEK_DATE = new Date(Date.now() - 5 * 86_400_000);
const WEEK_DAY = WEEK_DATE.toISOString().slice(0, 10);
const WEEK_MODIFIED = Math.floor(WEEK_DATE.getTime() / 1000);
const MAIL_PATH = '/sample/.mail';
const OBJECTS_PATH = `${MAIL_PATH}/objects`;

const textEncoder = new TextEncoder();
const b64 = (text) => Buffer.from(text, 'utf8').toString('base64url');

const rawMessage = ({ from, to, cc, subject, body, id, hour, day = DAY }) => [
  `From: ${from}`,
  `To: ${to}`,
  ...(cc ? [`Cc: ${cc}`] : []),
  `Subject: ${subject}`,
  `Date: ${new Date(`${day}T${hour}:00:00Z`).toUTCString()}`,
  `Message-ID: <${id}@example.com>`,
  'Content-Type: text/plain; charset=utf-8',
  '',
  body,
].join('\r\n');

const FIXTURES = [
  {
    id: '019965b0-0000-7000-8000-000000000001',
    subject: 'Urgent renewal',
    from: 'Alice Alpha <alice@alpha.example>',
    to: 'sample@puter.email',
    cc: 'bob@other.example',
    hour: '09',
    body: 'Please handle this today.',
  },
  {
    id: '019965b0-0000-7000-8000-000000000002',
    subject: 'Cc only notice',
    from: 'Beta Bot <beta@beta.example>',
    to: 'someone@other.example',
    cc: 'sample@puter.email',
    hour: '10',
    // The keyword sits well past the preview snippet, so only the full body
    // read can find it.
    body: `${'preview filler '.repeat(40)}The release codeword is zephyr for the team.`,
  },
  {
    id: '019965b0-0000-7000-8000-000000000003',
    subject: 'Regular update',
    from: 'Carol Gamma <carol@gamma.example>',
    to: 'someone@other.example',
    cc: 'carol@gamma.example',
    hour: '11',
    body: 'Nothing to see here.',
  },
  {
    id: '019965b0-0000-7000-8000-000000000004',
    subject: 'Invoice 42',
    from: 'Delta Billing <delta@delta.example>',
    to: 'someone@other.example',
    hour: '12',
    body: 'Please pay within thirty days.',
  },
  {
    id: '019965b0-0000-7000-8000-000000000008',
    subject: 'Old notice',
    from: 'Old Sender <old@old.example>',
    to: 'old-reader@old.example',
    hour: '08',
    day: OLD_DAY,
    modified: OLD_MODIFIED,
    body: 'An older message outside the shorter reminder periods.',
  },
  {
    id: '019965b0-0000-7000-8000-000000000009',
    subject: 'Week notice',
    from: 'Week Sender <week@week.example>',
    to: 'week-reader@week.example',
    hour: '08',
    day: WEEK_DAY,
    modified: WEEK_MODIFIED,
    body: 'A message from earlier this week.',
  },
];

const buildFiles = (basePath, fixtures) => fixtures.map((fixture) => {
  const day = fixture.day ?? DAY;
  const name = `${fixture.id}--${b64(fixture.subject)}`;
  const raw = textEncoder.encode(rawMessage(fixture));
  return {
    name,
    raw,
    day,
    modified: fixture.modified ?? FIXTURE_MODIFIED,
    path: `${basePath}/${day}/${name}`,
  };
});

const FILES = buildFiles(OBJECTS_PATH, FIXTURES);

const RULE_BOX = 'f-rule-inbox';
const RULE_CHILD_BOX = 'f-rule-child';
const OTHER_BOX = 'f-other';
const RULE_FOLDERS = [
  { box: RULE_BOX, name: '规则收件箱', path: '规则收件箱', depth: 0 },
  { box: RULE_CHILD_BOX, name: 'ally', path: '规则收件箱/ally', depth: 1 },
  { box: OTHER_BOX, name: 'Archive', path: 'Archive', depth: 0 },
];
const CUSTOM_FIXTURES = [
  {
    box: RULE_BOX,
    id: '019965b0-0000-7000-8000-000000000005',
    subject: 'Rule folder notice',
    from: 'Rule Sender <rule@alpha.example>',
    to: 'sample@puter.email',
    hour: '13',
    body: 'Please handle this in the rule inbox.',
  },
  {
    box: RULE_CHILD_BOX,
    id: '019965b0-0000-7000-8000-000000000006',
    subject: 'Rule child notice',
    from: 'Child Sender <child@alpha.example>',
    to: 'sample@puter.email',
    hour: '14',
    body: 'Please handle this in a rule inbox subfolder.',
  },
  {
    box: OTHER_BOX,
    id: '019965b0-0000-7000-8000-000000000007',
    subject: 'Other folder notice',
    from: 'Archive Sender <archive@alpha.example>',
    to: 'sample@puter.email',
    hour: '15',
    body: 'This folder is outside the reminder scope.',
  },
];
const filesByBase = new Map([[OBJECTS_PATH, FILES]]);
for (const fixture of CUSTOM_FIXTURES) {
  const base = `${MAIL_PATH}/${fixture.box}`;
  const files = filesByBase.get(base) ?? [];
  files.push(...buildFiles(base, [fixture]));
  filesByBase.set(base, files);
}
const ALL_FILES = [...filesByBase.values()].flat();

const fs = {
  async readdir(dir) {
    for (const [base, files] of filesByBase) {
      if (dir === base) {
        return [...new Set(files.map((file) => file.day))]
          .map((day) => ({ name: day, path: `${base}/${day}`, is_dir: true }));
      }
      if (dir.startsWith(`${base}/`)) {
        const day = dir.slice(base.length + 1);
        const dayFiles = files.filter((file) => file.day === day);
        if (dayFiles.length) {
          return dayFiles.map((file) => ({
            name: file.name,
            path: file.path,
            is_dir: false,
            size: file.raw.length,
            modified: file.modified,
          }));
        }
      }
    }
    throw new Error(`No such directory: ${dir}`);
  },
  async read(at, opts = {}) {
    const file = ALL_FILES.find((item) => item.path === at);
    if (!file) throw new Error(`No such file: ${at}`);
    return new Blob([opts.byte_count ? file.raw.slice(0, opts.byte_count) : file.raw]);
  },
};

let root;
let calls;

const mount = async ({ prefs = {}, settings, customFolders = [] } = {}) => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  calls = [];
  const app = renderApp(root, {
    fs,
    mailPath: MAIL_PATH,
    objectsPath: OBJECTS_PATH,
    sample: true,
    account: { username: 'sample@puter.email' },
    ...(customFolders.length ? { customFolders } : {}),
    settings: settings ?? createHostSettings(prefs),
    onCompose: (prefill, hooks) => calls.push({ prefill, hooks }),
  });
  await settle(300);
  return app;
};

const mountSample = async ({ prefs = {} } = {}) => {
  const sample = createSampleMailbox();
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  calls = [];
  const app = renderApp(root, {
    fs: sample.fs,
    mailPath: sample.mailPath,
    objectsPath: sample.objectsPath,
    sample: true,
    account: { username: 'sample' },
    settings: createHostSettings(prefs),
    onCompose: (prefill, hooks) => calls.push({ prefill, hooks }),
  });
  await settle(400);
  return app;
};

const rowFor = (subject) => [...root.querySelectorAll('.row')]
  .filter((row) => !row.hidden)
  .find((row) => row.querySelector('.row-subject').textContent === subject);

const actOnRow = async (subject, label) => {
  [...rowFor(subject).querySelectorAll('.row-action')]
    .find((button) => (button.getAttribute('aria-label') || '').startsWith(label))
    .click();
  await settle(250);
};

const openFolder = async (label) => {
  [...root.querySelectorAll('.nav-item')]
    .find((item) => item.querySelector('.nav-label')?.textContent === label)
    .click();
  await settle(250);
};

const undoLast = async () => {
  [...document.querySelectorAll('.toast-action')].at(-1).click();
  await settle(250);
};

const banner = () => root.querySelector('.priority-reminder');
const reminderTexts = () => [...root.querySelectorAll(
  '.priority-reminder-group:not(.priority-reminder-clone) .priority-reminder-item',
)].map((node) => node.textContent);
const reminderButton = (subject) => [...root.querySelectorAll(
  '.priority-reminder-group:not(.priority-reminder-clone) .priority-reminder-item',
)].find((node) => node.textContent === subject);
const replyButton = (label = 'Reply') => [...root.querySelectorAll('.msg-reply .btn')]
  .find((btn) => btn.textContent.trim() === label);

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => {
  root?.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
});

describe('priority reminder banner', () => {
  it('stays hidden with no rules and sits beside the search box', async () => {
    await mount();
    expect(banner()).not.toBeNull();
    expect(banner().hidden).toBe(true);
    expect(banner().previousElementSibling.classList.contains('search')).toBe(true);
    expect(banner().nextElementSibling.classList.contains('topbar-actions')).toBe(true);
    expect(reminderTexts()).toEqual([]);
  });

  it('matches recipient positions from To only and ignores Cc', async () => {
    await mount({
      prefs: {
        remindRecipientFirst: true,
        remindRecipientSecond: true,
        remindRecipientLater: true,
      },
    });
    await waitFor(() => reminderTexts().length === 1);

    expect(banner().hidden).toBe(false);
    expect(reminderTexts()).toEqual(['Urgent renewal']);
    expect(banner().querySelector('.priority-reminder-label').textContent)
      .toContain('Priority reminders');
    expect(banner().querySelectorAll('.priority-reminder-group:not(.priority-reminder-clone)'))
      .toHaveLength(1);
    expect(banner().querySelectorAll('.priority-reminder-group:not(.priority-reminder-clone) .priority-reminder-item'))
      .toHaveLength(1);
    const clone = banner().querySelector('.priority-reminder-clone');
    expect(clone.getAttribute('aria-hidden')).toBe('true');
    expect(clone.querySelectorAll('.priority-reminder-item')).toHaveLength(1);
    expect(reminderButton('Cc only notice')).toBeUndefined();
    expect(reminderButton('Urgent renewal').getAttribute('aria-label'))
      .toBe('Open reminder: Urgent renewal');
    expect(reminderButton('Urgent renewal').title).toBe('Urgent renewal');

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal');
    expect(root.querySelector('.msg-subject').textContent).toBe('Urgent renewal');
    expect(banner().hidden).toBe(false);
  });

  it('applies split host rule changes live, including body and recipient address matches', async () => {
    const app = await mount();
    expect(banner().hidden).toBe(true);
    const base = {
      remindRecipientFirst: false,
      remindRecipientSecond: false,
      remindRecipientLater: false,
      remindSubjectKeywords: '',
      remindSubjectKeywordsEnabled: true,
      remindBodyKeywords: '',
      remindBodyKeywordsEnabled: true,
      remindSenderAddressKeywords: '',
      remindSenderAddressKeywordsEnabled: true,
      remindRecipientAddressKeywords: '',
      remindRecipientAddressKeywordsEnabled: true,
    };

    await app.applyPreferences({
      ...base,
      remindSenderAddressKeywords: 'beta bot, alice@alpha.example',
    });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    await app.applyPreferences({
      ...base,
      remindSenderAddressKeywords: 'beta bot, alice@alpha.example',
      remindSenderAddressKeywordsEnabled: false,
      remindSubjectKeywords: 'invoice',
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Invoice 42']);

    await app.applyPreferences({
      ...base,
      remindSubjectKeywords: 'invoice',
      remindSubjectKeywordsEnabled: false,
      remindBodyKeywords: 'zephyr',
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Cc only notice']);

    await app.applyPreferences({
      ...base,
      remindBodyKeywords: 'zephyr',
      remindBodyKeywordsEnabled: false,
      remindRecipientFirst: true,
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Urgent renewal']);

    await app.applyPreferences({
      ...base,
      remindRecipientSecond: true,
    });
    await waitFor(() => reminderTexts().length === 0);
    expect(banner().hidden).toBe(true);

    await app.applyPreferences({
      ...base,
      remindRecipientLater: true,
    });
    await waitFor(() => banner().hidden);
    expect(reminderTexts()).toEqual([]);

    await app.applyPreferences({
      ...base,
      remindRecipientFirst: true,
      remindRecipientLater: true,
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Urgent renewal']);

    await app.applyPreferences({
      ...base,
      remindRecipientAddressKeywords: 'bob@other.example',
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Urgent renewal']);

    await app.applyPreferences({
      ...base,
      remindRecipientAddressKeywords: 'someone@other.example',
    });
    await waitFor(() => reminderTexts().length === 3);
    expect(reminderTexts().sort()).toEqual(['Cc only notice', 'Invoice 42', 'Regular update']);

    await app.applyPreferences({
      ...base,
      remindRecipientAddressKeywords: 'bob@other.example',
      remindRecipientAddressKeywordsEnabled: false,
    });
    await waitFor(() => banner().hidden);
    expect(reminderTexts()).toEqual([]);

    await app.applyPreferences({
      ...base,
      remindSenderAddressKeywords: 'beta bot, alice@alpha.example',
      remindSenderAddressKeywordsEnabled: false,
      remindSubjectKeywords: 'invoice',
      remindBodyKeywords: 'zephyr',
      remindBodyKeywordsEnabled: false,
      remindRecipientAddressKeywords: 'bob@other.example',
      remindRecipientAddressKeywordsEnabled: false,
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Invoice 42']);

    await app.applyPreferences({
      ...base,
      remindSubjectKeywords: 'invoice',
      remindSubjectKeywordsEnabled: false,
      remindBodyKeywords: 'zephyr',
      remindBodyKeywordsEnabled: true,
      remindRecipientAddressKeywords: 'bob@other.example',
      remindRecipientAddressKeywordsEnabled: false,
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Cc only notice']);

    await app.applyPreferences({
      ...base,
      remindBodyKeywords: 'zephyr',
      remindBodyKeywordsEnabled: false,
      remindRecipientAddressKeywords: 'bob@other.example',
      remindRecipientAddressKeywordsEnabled: true,
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Urgent renewal']);

    await app.applyPreferences({
      ...base,
      remindSubjectKeywords: 'notice',
      remindWithinDays: 30,
    });
    await waitFor(() => reminderTexts().length === 3);
    expect(reminderTexts().sort()).toEqual(['Cc only notice', 'Old notice', 'Week notice']);

    await app.applyPreferences({
      ...base,
      remindSubjectKeywords: 'notice',
      remindWithinDays: 7,
    });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts().sort()).toEqual(['Cc only notice', 'Week notice']);

    await app.applyPreferences({
      ...base,
      remindSubjectKeywords: 'notice',
      remindWithinDays: 3,
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Cc only notice']);
  });

  it('only applies reminders to Inbox and the 规则收件箱 folder tree', async () => {
    await mount({
      prefs: { remindRecipientFirst: true },
      customFolders: RULE_FOLDERS,
    });
    await waitFor(() => reminderTexts().length === 3);
    expect(reminderTexts()).toEqual([
      'Rule child notice',
      'Rule folder notice',
      'Urgent renewal',
    ]);

    const archiveNav = [...root.querySelectorAll('.nav-item.is-custom')]
      .find((item) => item.querySelector('.nav-label').textContent === 'Archive');
    archiveNav.click();
    await waitFor(() => root.querySelector('.row-subject')?.textContent === 'Other folder notice');
    await settle(120);
    expect(reminderTexts()).toEqual([
      'Rule child notice',
      'Rule folder notice',
      'Urgent renewal',
    ]);

    reminderButton('Rule child notice').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Rule child notice');
    expect(root.querySelector('.nav-item[aria-current="true"] .nav-label').textContent).toBe('ally');
    expect(reminderTexts()).toEqual([
      'Rule child notice',
      'Rule folder notice',
      'Urgent renewal',
    ]);
  });

  it('starts and stops scanning 规则收件箱 folders as the host adds or removes them', async () => {
    await mount({ prefs: { remindRecipientFirst: true } });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Urgent renewal']);

    const notice = (folders) => globalThis.dispatchEvent(new CustomEvent('bkcad-host-notice', {
      detail: { type: 'notice', kind: 'mail-folders', folders },
    }));
    notice(RULE_FOLDERS);
    await waitFor(() => reminderTexts().length === 3);
    expect(reminderTexts()).toEqual([
      'Rule child notice',
      'Rule folder notice',
      'Urgent renewal',
    ]);

    notice([]);
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Urgent renewal']);
  });

  it('ends delayed-reading reminders in 规则收件箱 like those in the inbox', async () => {
    await mount({
      prefs: {
        remindRecipientFirst: true,
        remindEndReply: false,
        remindEndRead: true,
        remindEndDeleted: true,
        remindReadSeconds: 1,
      },
      customFolders: RULE_FOLDERS,
    });
    await waitFor(() => reminderTexts().length === 3);

    reminderButton('Rule folder notice').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Rule folder notice'
      && replyButton());
    await waitFor(() => reminderTexts().length === 2, 2500);
    expect(reminderTexts()).toEqual(['Rule child notice', 'Urgent renewal']);
  });

  it('keeps each reminder until that message is replied to', async () => {
    await mount({
      prefs: {
        remindRecipientFirst: true,
        remindRecipientSecond: true,
        remindRecipientLater: true,
        remindBodyKeywords: 'zephyr',
      },
    });
    await waitFor(() => reminderTexts().length === 2);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    replyButton().click();
    expect(calls).toHaveLength(1);
    expect(calls[0].prefill.kind).toBe('reply');
    expect(calls[0].prefill.repliedId).toBe(FIXTURES[0].id + '--' + b64('Urgent renewal'));
    calls[0].hooks.onReplied(calls[0].prefill.repliedId);

    expect(banner().hidden).toBe(false);
    expect(reminderTexts()).toEqual(['Cc only notice']);

    reminderButton('Cc only notice').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Cc only notice' && replyButton());
    replyButton().click();
    expect(calls).toHaveLength(2);
    expect(calls[1].prefill.repliedId).toBe(FIXTURES[1].id + '--' + b64('Cc only notice'));
    calls[1].hooks.onReplied(calls[1].prefill.repliedId);

    expect(banner().hidden).toBe(true);
    expect(reminderTexts()).toEqual([]);
    expect(root.querySelector('.priority-reminder-track').children).toHaveLength(0);
  });

  it('ends a reminder after the message body is read for the delayed-reading time', async () => {
    await mount({
      prefs: {
        remindRecipientFirst: true,
        remindRecipientSecond: true,
        remindRecipientLater: true,
        remindBodyKeywords: 'zephyr',
        remindEndReply: false,
        remindEndRead: true,
        remindEndDeleted: true,
        remindReadSeconds: 1,
      },
    });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);
    await settle(400);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    await waitFor(() => reminderTexts().length === 1, 2500);
    expect(reminderTexts()).toEqual(['Cc only notice']);
    await settle(300);
    expect(reminderTexts()).toEqual(['Cc only notice']);
  });

  it('pauses and resets delayed reading when the message is closed', async () => {
    await mount({
      prefs: {
        remindRecipientFirst: true,
        remindRecipientSecond: true,
        remindRecipientLater: true,
        remindBodyKeywords: 'zephyr',
        remindEndReply: false,
        remindEndRead: true,
        remindEndDeleted: true,
        remindReadSeconds: 1,
      },
    });
    await waitFor(() => reminderTexts().length === 2);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    await settle(500);
    root.querySelector('.msg-toolbar [aria-label="Back to list"]').click();
    await waitFor(() => !root.querySelector('.msg-subject'));
    await settle(800);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    await settle(350);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);
    await waitFor(() => reminderTexts().length === 1, 2000);
    expect(reminderTexts()).toEqual(['Cc only notice']);
  });

  it('applies handling method and reading time changes while a message is open', async () => {
    const app = await mount({
      prefs: {
        remindRecipientFirst: true,
        remindRecipientSecond: true,
        remindRecipientLater: true,
        remindBodyKeywords: 'zephyr',
        remindEndReply: false,
        remindEndRead: true,
        remindEndDeleted: true,
        remindReadSeconds: 60,
      },
    });
    await waitFor(() => reminderTexts().length === 2);
    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());

    await app.applyPreferences({
      remindRecipientFirst: true,
      remindRecipientSecond: true,
      remindRecipientLater: true,
      remindBodyKeywords: 'zephyr',
      remindEndReply: true,
      remindEndRead: false,
      remindEndDeleted: true,
      remindReadSeconds: 1,
    });
    await settle(1200);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    await app.applyPreferences({
      remindRecipientFirst: true,
      remindRecipientSecond: true,
      remindRecipientLater: true,
      remindBodyKeywords: 'zephyr',
      remindEndReply: false,
      remindEndRead: true,
      remindEndDeleted: true,
      remindReadSeconds: 1,
    });
    await waitFor(() => reminderTexts().length === 1, 2000);
    expect(reminderTexts()).toEqual(['Cc only notice']);
  });

  it('validates delayed reading in the standalone reminder dialog and saves it', async () => {
    const settings = createSettings('reminder-delay-dialog', memoryStorage());
    await mount({ settings });

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();

    const panel = document.querySelector('.reminder-panel');
    expect(panel.textContent).toContain(
      'These rules only apply to messages in Inbox and the 规则收件箱 folder (including its subfolders).');
    expect(panel.textContent).toContain(
      'The reminder ends as soon as any checked method is met; unselected methods do not count.');
    const endReply = panel.querySelector('#reminder-end-reply');
    const endRead = panel.querySelector('#reminder-end-read');
    const endDeleted = panel.querySelector('#reminder-end-deleted');
    const seconds = panel.querySelector('#reminder-read-seconds');
    const form = panel.querySelector('form');
    expect(endReply.type).toBe('checkbox');
    expect(endRead.type).toBe('checkbox');
    expect(endDeleted.type).toBe('checkbox');
    expect(endReply.checked).toBe(true);
    expect(endRead.checked).toBe(false);
    expect(endDeleted.checked).toBe(true);
    expect(seconds.value).toBe('10');
    expect(seconds.disabled).toBe(true);

    endReply.click();
    endDeleted.click();
    expect(endReply.checked).toBe(false);
    expect(endDeleted.checked).toBe(false);
    expect(endRead.checked).toBe(false);
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(30);
    expect(document.querySelector('.reminder-panel')).toBe(panel);
    expect(panel.querySelector('#reminder-end-error').hidden).toBe(false);
    expect(settings.get('remindEndReply', true)).toBe(true);
    expect(settings.get('remindEndDeleted', true)).toBe(true);

    endRead.click();
    expect(endRead.checked).toBe(true);
    expect(panel.querySelector('#reminder-end-error').hidden).toBe(true);
    expect(seconds.disabled).toBe(false);
    seconds.value = '0';
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(30);
    expect(document.querySelector('.reminder-panel')).toBe(panel);
    expect(panel.querySelector('#reminder-read-seconds-error').hidden).toBe(false);
    expect(settings.get('remindEndRead', false)).toBe(false);

    seconds.value = '25';
    seconds.dispatchEvent(new Event('input', { bubbles: true }));
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);
    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(settings.get('remindEndReply', true)).toBe(false);
    expect(settings.get('remindEndRead', false)).toBe(true);
    expect(settings.get('remindEndDeleted', true)).toBe(false);
    expect(settings.get('remindReadSeconds', 10)).toBe(25);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const reopened = document.querySelector('.reminder-panel');
    expect(reopened.querySelector('#reminder-end-reply').checked).toBe(false);
    expect(reopened.querySelector('#reminder-end-read').checked).toBe(true);
    expect(reopened.querySelector('#reminder-end-deleted').checked).toBe(false);
    expect(reopened.querySelector('#reminder-read-seconds').value).toBe('25');
    expect(reopened.querySelector('#reminder-read-seconds').disabled).toBe(false);
    [...reopened.querySelectorAll('button')].find((node) => node.textContent.trim() === 'Cancel').click();
    await settle(30);
  });

  it('limits the reminder period from the standalone dialog and applies it live', async () => {
    const settings = createSettings('reminder-period-dialog', memoryStorage());
    settings.set('remindSubjectKeywordsEnabled', true);
    settings.set('remindSubjectKeywords', 'notice');
    await mount({ settings });
    await waitFor(() => reminderTexts().length === 3);
    expect(reminderTexts().sort()).toEqual(['Cc only notice', 'Old notice', 'Week notice']);

    const openDialog = async () => {
      root.querySelector('[aria-label="Settings"]').click();
      await settle(30);
      [...document.querySelectorAll('.menu .menu-item')]
        .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
      return document.querySelector('.reminder-panel');
    };
    const panel = await openDialog();
    const period = panel.querySelector('.reminder-period');
    const endMode = panel.querySelector('.reminder-end-mode');
    const actions = panel.querySelector('.confirm-actions');
    expect(period).not.toBeNull();
    expect(endMode.nextElementSibling).toBe(period);
    expect(period.nextElementSibling).toBe(actions);
    expect(period.querySelector('.reminder-label').textContent).toBe('Reminder period');
    const month = panel.querySelector('#reminder-within-month');
    const week = panel.querySelector('#reminder-within-week');
    const days = panel.querySelector('#reminder-within-days');
    expect([month.type, week.type, days.type]).toEqual(['radio', 'radio', 'radio']);
    expect([month.name, week.name, days.name]).toEqual([
      'reminder-within', 'reminder-within', 'reminder-within',
    ]);
    expect(month.closest('label').textContent).toBe('Only remind messages from the last month');
    expect(week.closest('label').textContent).toBe('Only remind messages from the last week');
    expect(days.closest('label').textContent).toBe('Only remind messages from the last 3 days');
    expect(month.checked).toBe(true);
    expect(week.checked).toBe(false);
    expect(days.checked).toBe(false);

    week.click();
    expect(month.checked).toBe(false);
    expect(week.checked).toBe(true);
    expect(days.checked).toBe(false);
    panel.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);
    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(settings.get('remindWithinDays', 30)).toBe(7);
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts().sort()).toEqual(['Cc only notice', 'Week notice']);

    const reopened = await openDialog();
    expect(reopened.querySelector('#reminder-within-month').checked).toBe(false);
    expect(reopened.querySelector('#reminder-within-week').checked).toBe(true);
    reopened.querySelector('#reminder-within-days').click();
    expect(reopened.querySelector('#reminder-within-week').checked).toBe(false);
    expect(reopened.querySelector('#reminder-within-days').checked).toBe(true);
    reopened.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);
    expect(settings.get('remindWithinDays', 30)).toBe(3);
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Cc only notice']);

    const finalPanel = await openDialog();
    expect(finalPanel.querySelector('#reminder-within-month').checked).toBe(false);
    expect(finalPanel.querySelector('#reminder-within-week').checked).toBe(false);
    expect(finalPanel.querySelector('#reminder-within-days').checked).toBe(true);
    [...finalPanel.querySelectorAll('button')].find((node) => node.textContent.trim() === 'Cancel').click();
    await settle(30);
    expect(document.querySelector('.reminder-panel')).toBeNull();
  });

  it('edits and saves split reminder rules from the standalone gear menu', async () => {
    const settings = createSettings('reminder-dialog', memoryStorage());
    await mount({ settings });
    expect(banner().hidden).toBe(true);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    const menuItem = [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders'));
    expect(menuItem).toBeTruthy();
    menuItem.click();

    const panel = document.querySelector('.reminder-panel');
    expect(panel).not.toBeNull();
    const recipientFirst = panel.querySelector('#reminder-recipient-first');
    const recipientSecond = panel.querySelector('#reminder-recipient-second');
    const recipientLater = panel.querySelector('#reminder-recipient-later');
    const recipientRow = recipientLater.closest('label').parentElement;
    expect(recipientFirst.closest('label').textContent).toBe('I am the first recipient');
    expect(recipientSecond.closest('label').textContent).toBe('I am the second recipient');
    expect(recipientLater.closest('label').textContent).toBe('I am the third or later recipient');
    expect(recipientRow.classList.contains('reminder-recipient-row')).toBe(true);
    expect(recipientRow.querySelector('.reminder-inline-hint').textContent)
      .toBe('Checks your address position in the To order; Cc addresses are not counted.');
    const subjectEnabled = panel.querySelector('#reminder-subject-keywords-enabled');
    const subject = panel.querySelector('#reminder-subject-keywords');
    const bodyEnabled = panel.querySelector('#reminder-body-keywords-enabled');
    const body = panel.querySelector('#reminder-body-keywords');
    const senderEnabled = panel.querySelector('#reminder-sender-address-keywords-enabled');
    const sender = panel.querySelector('#reminder-sender-address-keywords');
    const recipientAddressEnabled = panel.querySelector('#reminder-recipient-address-keywords-enabled');
    const recipientAddress = panel.querySelector('#reminder-recipient-address-keywords');
    expect(recipientFirst.checked).toBe(false);
    expect(recipientSecond.checked).toBe(false);
    expect(recipientLater.checked).toBe(false);
    expect(subjectEnabled.checked).toBe(false);
    expect(subject.disabled).toBe(true);
    expect(bodyEnabled.checked).toBe(false);
    expect(body.disabled).toBe(true);
    expect(senderEnabled.checked).toBe(false);
    expect(sender.disabled).toBe(true);
    expect(recipientAddressEnabled.checked).toBe(false);
    expect(recipientAddress.disabled).toBe(true);

    recipientFirst.checked = true;
    recipientLater.checked = true;
    const enableRule = (toggle, input) => {
      toggle.checked = true;
      toggle.dispatchEvent(new Event('change', { bubbles: true }));
      expect(input.disabled).toBe(false);
    };
    enableRule(subjectEnabled, subject);
    enableRule(bodyEnabled, body);
    enableRule(senderEnabled, sender);
    enableRule(recipientAddressEnabled, recipientAddress);
    subject.value = 'Urgent；invoice';
    body.value = 'zephyr';
    sender.value = ' Alpha@Example.com， beta@example.com ; alpha@example.com\n';
    recipientAddress.value = 'bob@other.example, BOB@other.example';

    panel.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);

    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(settings.get('remindRecipientFirst', false)).toBe(true);
    expect(settings.get('remindRecipientSecond', true)).toBe(false);
    expect(settings.get('remindRecipientLater', false)).toBe(true);
    expect(settings.get('remindSubjectKeywordsEnabled', false)).toBe(true);
    expect(settings.get('remindSubjectKeywords', '')).toBe('Urgent, invoice');
    expect(settings.get('remindBodyKeywordsEnabled', false)).toBe(true);
    expect(settings.get('remindBodyKeywords', '')).toBe('zephyr');
    expect(settings.get('remindSenderAddressKeywordsEnabled', false)).toBe(true);
    expect(settings.get('remindSenderAddressKeywords', '')).toBe('Alpha@Example.com, beta@example.com');
    expect(settings.get('remindRecipientAddressKeywordsEnabled', false)).toBe(true);
    expect(settings.get('remindRecipientAddressKeywords', '')).toBe('bob@other.example');
    expect([...document.querySelectorAll('.toast')].map((node) => node.textContent).join(' '))
      .toContain('Priority reminder settings saved.');
    await waitFor(() => reminderTexts().length === 3);
    expect(reminderTexts().sort()).toEqual(['Cc only notice', 'Invoice 42', 'Urgent renewal']);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const reopened = document.querySelector('.reminder-panel');
    expect(reopened.querySelector('#reminder-recipient-first').checked).toBe(true);
    expect(reopened.querySelector('#reminder-recipient-second').checked).toBe(false);
    expect(reopened.querySelector('#reminder-recipient-later').checked).toBe(true);
    expect(reopened.querySelector('#reminder-subject-keywords-enabled').checked).toBe(true);
    expect(reopened.querySelector('#reminder-subject-keywords').disabled).toBe(false);
    expect(reopened.querySelector('#reminder-subject-keywords').value).toBe('Urgent, invoice');
    expect(reopened.querySelector('#reminder-body-keywords-enabled').checked).toBe(true);
    expect(reopened.querySelector('#reminder-body-keywords').disabled).toBe(false);
    expect(reopened.querySelector('#reminder-body-keywords').value).toBe('zephyr');
    expect(reopened.querySelector('#reminder-sender-address-keywords-enabled').checked).toBe(true);
    expect(reopened.querySelector('#reminder-sender-address-keywords').disabled).toBe(false);
    expect(reopened.querySelector('#reminder-sender-address-keywords').value)
      .toBe('Alpha@Example.com, beta@example.com');
    expect(reopened.querySelector('#reminder-recipient-address-keywords-enabled').checked).toBe(true);
    expect(reopened.querySelector('#reminder-recipient-address-keywords').disabled).toBe(false);
    expect(reopened.querySelector('#reminder-recipient-address-keywords').value).toBe('bob@other.example');
    expect(reopened.querySelector('#reminder-end-reply').checked).toBe(true);
    expect(reopened.querySelector('#reminder-end-read').checked).toBe(false);
    expect(reopened.querySelector('#reminder-end-deleted').checked).toBe(true);
    expect(reopened.querySelector('#reminder-read-seconds').value).toBe('10');
    [...reopened.querySelectorAll('button')].find((node) => node.textContent.trim() === 'Cancel').click();
    await settle(30);
    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(reminderTexts().sort()).toEqual(['Cc only notice', 'Invoice 42', 'Urgent renewal']);
  });

  it('keeps disabled rule text and infers legacy lists in the standalone dialog', async () => {
    const legacySettings = createSettings('reminder-dialog-legacy', memoryStorage());
    legacySettings.set('remindRecipient', true);
    legacySettings.set('remindSenders', 'alice@alpha.example');
    legacySettings.set('remindKeywords', 'zephyr');
    await mount({ settings: legacySettings });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const legacyPanel = document.querySelector('.reminder-panel');
    expect(legacyPanel.querySelector('#reminder-recipient-first').checked).toBe(true);
    expect(legacyPanel.querySelector('#reminder-recipient-second').checked).toBe(true);
    expect(legacyPanel.querySelector('#reminder-recipient-later').checked).toBe(true);
    expect(legacyPanel.querySelector('#reminder-subject-keywords-enabled').checked).toBe(true);
    expect(legacyPanel.querySelector('#reminder-subject-keywords').disabled).toBe(false);
    expect(legacyPanel.querySelector('#reminder-subject-keywords').value).toBe('zephyr');
    expect(legacyPanel.querySelector('#reminder-body-keywords-enabled').checked).toBe(true);
    expect(legacyPanel.querySelector('#reminder-body-keywords').disabled).toBe(false);
    expect(legacyPanel.querySelector('#reminder-body-keywords').value).toBe('zephyr');
    expect(legacyPanel.querySelector('#reminder-sender-address-keywords-enabled').checked).toBe(true);
    expect(legacyPanel.querySelector('#reminder-sender-address-keywords').disabled).toBe(false);
    expect(legacyPanel.querySelector('#reminder-sender-address-keywords').value).toBe('alice@alpha.example');
    expect(legacyPanel.querySelector('#reminder-recipient-address-keywords-enabled').checked).toBe(false);
    expect(legacyPanel.querySelector('#reminder-recipient-address-keywords').disabled).toBe(true);
    [...legacyPanel.querySelectorAll('button')].find((node) => node.textContent.trim() === 'Cancel').click();
    await settle(30);
    root.remove();

    const settings = createSettings('reminder-dialog-disabled', memoryStorage());
    settings.set('remindSendersEnabled', false);
    settings.set('remindSenders', 'alice@alpha.example');
    settings.set('remindKeywordsEnabled', false);
    settings.set('remindKeywords', 'zephyr');
    await mount({ settings });
    await settle();
    expect(banner().hidden).toBe(true);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const panel = document.querySelector('.reminder-panel');
    const subjectEnabled = panel.querySelector('#reminder-subject-keywords-enabled');
    const subject = panel.querySelector('#reminder-subject-keywords');
    const bodyEnabled = panel.querySelector('#reminder-body-keywords-enabled');
    const body = panel.querySelector('#reminder-body-keywords');
    const senderEnabled = panel.querySelector('#reminder-sender-address-keywords-enabled');
    const sender = panel.querySelector('#reminder-sender-address-keywords');
    expect(panel.querySelector('#reminder-recipient-first').checked).toBe(false);
    expect(panel.querySelector('#reminder-recipient-second').checked).toBe(false);
    expect(panel.querySelector('#reminder-recipient-later').checked).toBe(false);
    expect(subjectEnabled.checked).toBe(false);
    expect(subject.disabled).toBe(true);
    expect(subject.value).toBe('zephyr');
    expect(bodyEnabled.checked).toBe(false);
    expect(body.disabled).toBe(true);
    expect(body.value).toBe('zephyr');
    expect(senderEnabled.checked).toBe(false);
    expect(sender.disabled).toBe(true);
    expect(sender.value).toBe('alice@alpha.example');

    senderEnabled.checked = true;
    senderEnabled.dispatchEvent(new Event('change', { bubbles: true }));
    expect(sender.disabled).toBe(false);
    panel.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);
    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(settings.get('remindSubjectKeywordsEnabled', true)).toBe(false);
    expect(settings.get('remindSubjectKeywords', '')).toBe('zephyr');
    expect(settings.get('remindBodyKeywordsEnabled', true)).toBe(false);
    expect(settings.get('remindBodyKeywords', '')).toBe('zephyr');
    expect(settings.get('remindSenderAddressKeywordsEnabled', false)).toBe(true);
    expect(settings.get('remindSenderAddressKeywords', '')).toBe('alice@alpha.example');
    expect(settings.get('remindRecipientAddressKeywordsEnabled', true)).toBe(false);
    expect(settings.get('remindRecipientAddressKeywords', 'x')).toBe('');
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Urgent renewal']);
  });

  it('keeps unchecked split rules in the standalone dialog', async () => {
    const settings = createSettings('reminder-dialog-split-disabled', memoryStorage());
    settings.set('remindSubjectKeywordsEnabled', false);
    settings.set('remindSubjectKeywords', 'urgent');
    settings.set('remindBodyKeywordsEnabled', true);
    settings.set('remindBodyKeywords', 'zephyr');
    settings.set('remindSenderAddressKeywordsEnabled', false);
    settings.set('remindSenderAddressKeywords', 'alice@alpha.example');
    settings.set('remindRecipientAddressKeywordsEnabled', false);
    settings.set('remindRecipientAddressKeywords', 'sample@puter.email');
    await mount({ settings });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Cc only notice']);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const panel = document.querySelector('.reminder-panel');
    const subjectEnabled = panel.querySelector('#reminder-subject-keywords-enabled');
    const subject = panel.querySelector('#reminder-subject-keywords');
    const bodyEnabled = panel.querySelector('#reminder-body-keywords-enabled');
    const body = panel.querySelector('#reminder-body-keywords');
    const senderEnabled = panel.querySelector('#reminder-sender-address-keywords-enabled');
    const sender = panel.querySelector('#reminder-sender-address-keywords');
    const recipientAddressEnabled = panel.querySelector('#reminder-recipient-address-keywords-enabled');
    const recipientAddress = panel.querySelector('#reminder-recipient-address-keywords');
    expect(panel.querySelector('#reminder-recipient-first').checked).toBe(false);
    expect(panel.querySelector('#reminder-recipient-second').checked).toBe(false);
    expect(panel.querySelector('#reminder-recipient-later').checked).toBe(false);
    expect(subjectEnabled.checked).toBe(false);
    expect(subject.disabled).toBe(true);
    expect(subject.value).toBe('urgent');
    expect(bodyEnabled.checked).toBe(true);
    expect(body.disabled).toBe(false);
    expect(body.value).toBe('zephyr');
    expect(senderEnabled.checked).toBe(false);
    expect(sender.disabled).toBe(true);
    expect(sender.value).toBe('alice@alpha.example');
    expect(recipientAddressEnabled.checked).toBe(false);
    expect(recipientAddress.disabled).toBe(true);
    expect(recipientAddress.value).toBe('sample@puter.email');

    recipientAddressEnabled.checked = true;
    recipientAddressEnabled.dispatchEvent(new Event('change', { bubbles: true }));
    expect(recipientAddress.disabled).toBe(false);
    panel.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);
    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(settings.get('remindRecipientFirst', true)).toBe(false);
    expect(settings.get('remindRecipientSecond', true)).toBe(false);
    expect(settings.get('remindRecipientLater', true)).toBe(false);
    expect(settings.get('remindSubjectKeywordsEnabled', true)).toBe(false);
    expect(settings.get('remindSubjectKeywords', '')).toBe('urgent');
    expect(settings.get('remindBodyKeywordsEnabled', false)).toBe(true);
    expect(settings.get('remindSenderAddressKeywordsEnabled', true)).toBe(false);
    expect(settings.get('remindSenderAddressKeywords', '')).toBe('alice@alpha.example');
    expect(settings.get('remindRecipientAddressKeywordsEnabled', false)).toBe(true);
    expect(settings.get('remindRecipientAddressKeywords', '')).toBe('sample@puter.email');
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);
  });

  it('ends a reminder when any one of the checked handling methods is met', async () => {
    await mount({
      prefs: {
        remindRecipientFirst: true,
        remindRecipientLater: true,
        remindBodyKeywords: 'zephyr',
        remindEndReply: true,
        remindEndRead: true,
        remindEndDeleted: true,
        remindReadSeconds: 1,
      },
    });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    replyButton().click();
    expect(calls).toHaveLength(1);
    calls[0].hooks.onReplied(calls[0].prefill.repliedId);
    expect(reminderTexts()).toEqual(['Cc only notice']);

    reminderButton('Cc only notice').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Cc only notice');
    expect(reminderTexts()).toEqual(['Cc only notice']);
    await waitFor(() => banner().hidden, 2500);
    expect(reminderTexts()).toEqual([]);
  });

  it('counts a deleted message as handled only when Deleted is checked', async () => {
    const subject = 'Welcome to your Puter mailbox';
    const app = await mountSample({
      prefs: {
        remindSubjectKeywords: subject,
        remindSubjectKeywordsEnabled: true,
        remindEndReply: false,
        remindEndRead: false,
        remindEndDeleted: true,
        remindReadSeconds: 1,
      },
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual([subject]);

    await settle(1200);
    expect(reminderTexts()).toEqual([subject]);

    reminderButton(subject).click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === subject && replyButton());
    replyButton().click();
    expect(calls).toHaveLength(1);
    calls[0].hooks.onReplied(calls[0].prefill.repliedId);
    expect(reminderTexts()).toEqual([subject]);
    root.querySelector('.msg-toolbar [aria-label="Back to list"]').click();
    await waitFor(() => !root.querySelector('.msg-subject'));

    await actOnRow(subject, 'Delete');
    expect(reminderTexts()).toEqual([]);
    await undoLast();
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual([subject]);

    await actOnRow(subject, 'Delete');
    await openFolder('Trash');
    await actOnRow(subject, 'Restore');
    await openFolder('Inbox');
    await waitFor(() => rowFor(subject));
    await settle(150);
    expect(reminderTexts()).toEqual([]);

    await app.applyPreferences({
      remindRecipientFirst: false,
      remindRecipientSecond: false,
      remindRecipientLater: false,
      remindSubjectKeywords: subject,
      remindSubjectKeywordsEnabled: true,
      remindBodyKeywords: '',
      remindBodyKeywordsEnabled: false,
      remindSenderAddressKeywords: '',
      remindSenderAddressKeywordsEnabled: false,
      remindRecipientAddressKeywords: '',
      remindRecipientAddressKeywordsEnabled: false,
      remindEndReply: false,
      remindEndRead: true,
      remindEndDeleted: false,
      remindReadSeconds: 60,
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual([subject]);
  });
});
