"""Run with a test maker credential against a disposable seeded database."""
import os
from playwright.sync_api import sync_playwright
with sync_playwright() as pw:
    browser=pw.chromium.launch(executable_path=os.getenv('CHROMIUM','/usr/bin/chromium'),args=['--disable-dev-shm-usage'])
    page=browser.new_page(viewport={"width":1360,"height":900})
    page.set_default_timeout(6000)
    errors=[]
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.goto(os.getenv("BASE_URL","http://127.0.0.1:5088"))
    page.get_by_label('Access key').fill(os.environ['Users__0__Key'])
    def click(text): page.get_by_role('button',name=text,exact=True).click()
    click('Open workspace')
    page.get_by_text('Weights balanced').wait_for()
    click('Create draft')
    page.get_by_role('button',name='Save draft').wait_for()
    click('Open Repayment Capacity')
    page.get_by_label('Title').fill('Capacity test')
    click('Apply changes')
    click('Save draft')
    page.get_by_text('Draft saved.').wait_for()
    page.get_by_text('Capacity test',exact=True).first.wait_for()
    page.once('dialog',lambda d:d.accept())
    click('Discard draft')
    page.get_by_role('button',name='Create draft').wait_for()
    click('JSONPath lab')
    page.locator('pre').filter(has_text='42000').wait_for()
    page.get_by_label('JSONPath',exact=True).fill('$.data.customers[1].balance')
    page.get_by_label('Selection').select_option('Single')
    page.get_by_text('17500',exact=True).wait_for()
    click('Simulator')
    click('Run simulation')
    page.locator('.results .pill').filter(has_text='ELIGIBLE').wait_for()
    page.locator('header select').nth(1).select_option('SME_WC')
    page.get_by_label('collateral value').wait_for()
    click('Run simulation')
    page.locator('.results .pill').filter(has_text='ELIGIBLE').wait_for()
    page.set_viewport_size({'width':390,'height':844})
    for tab in ['Scorecard','Decision rules','Data sources','History','Simulator']:
        click(tab)
        assert page.evaluate('document.documentElement.scrollWidth<=innerWidth'),tab
    assert not errors,errors
    browser.close()
    print('PASS browser draft, JSONPath, both simulators, mobile layout')
