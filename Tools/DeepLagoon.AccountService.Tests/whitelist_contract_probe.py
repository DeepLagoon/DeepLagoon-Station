"""Check real whitelist history JSON against the companion Bot's parser and views."""
import asyncio
import json
import os
import sys

import test_fixture_env
from ss14_api import SS14Api
from whitelist_intake import past_ban_lines, whitelist_review_text


async def main():
    os.environ['SS14_WHITELIST_API_TOKEN'] = 'w' * 64
    api = SS14Api(account_base=sys.argv[1])
    target = 1554164947804487771
    summary = await api.request('whitelist_check', target)
    assert summary['review']['has_past_bans'] is True
    assert summary['review']['active_ban'] is False
    assert 'ban_history' not in summary['review']
    public = whitelist_review_text({'flags': json.dumps(['has_past_bans'])})
    assert 'не блокируют' in public and 'Synthetic expired' not in public

    details = await api.request('whitelist_check', target, include_accounts=True)
    bans = details['review']['ban_history']
    assert len(bans) == 2
    private = '\n'.join(past_ban_lines(bans))
    assert 'Synthetic expired' in private and 'Synthetic repealed' in private
    assert 'истёк по сроку' in private and 'снят вручную' in private
    assert 'Назначенный срок: 7 д.' in private and 'Назначенный срок: бессрочно' in private
    assert 'Дата выдачи: <t:' in private and 'Снят вручную: <t:' in private
    granted = await api.request('whitelist', target)
    assert granted['existing'] is False and granted['review']['active_ban'] is False
    assert granted['review']['has_past_bans'] is True and 'ban_history' not in granted['review']
    print('Verified actual AccountService -> Bot history, privacy and nonblocking grant')


asyncio.run(main())
