"""Integration checks against the demo host. Publishes a copy on a disposable test DB."""
import copy, json, os, uuid
from urllib.request import Request, urlopen
from urllib.error import HTTPError

base=os.getenv('BASE_URL','http://127.0.0.1:5088')+'/api/v1'
admin='/admin/JBPLC/E_LOAN'
score='/credit-score/evaluate'
def call(route, data=None, method=None, user=0, status=200):
    headers={'Content-Type':'application/json'}
    if user is not None:
        headers['Authorization']='Bearer '+os.environ[f'Users__{user}__Key']
    try:
        r=urlopen(Request(base+route,method=method,headers=headers,data=json.dumps(data).encode() if data is not None else None))
    except HTTPError as err:
        r=err
    body=r.read()
    assert r.status==status,(route,r.status,body[:130])
    return json.loads(body) if body else None

def uid(): return str(uuid.uuid4())
call('/session',user=None,status=401)
assert call('/session')['Synthetic']
call('/admin/DEMO/E_LOAN/versions',user=2,status=403)
call('/admin/JBPLC/SME_WC/versions',user=2,status=403)
versions=call(admin+'/versions')
live=next(x['Version'] for x in versions if x['State']=='Published')
rules=call(admin+'/versions/'+str(live))['Rules']
fields=dict(account_no='TEST-J',segment='PAYROLL',employment_status='PERMANENT',date_of_joining='2015-01-01',other_bank_emi_total=1500,other_bank_cc_limit_total=20000)
b=dict(OrganizationCode='JBPLC',ProductCode='E_LOAN',RequestId=uid(),Fields=fields)
result=call(score,b)
assert result['Eligible']==50000 and result['Decision']=='ELIGIBLE' and result['Approved'] is None
assert len(result['SourceCalls'])==2
assert call(score,b)==result
call(score,dict(b,RequestedAmount=15000),status=409)
eid=result['EvaluationId']
assert call('/credit-score/JBPLC/E_LOAN/'+eid)==result
call('/credit-score/DEMO/E_LOAN/'+eid,status=404)
call('/credit-score/JBPLC/SME_WC/'+eid,status=404)
print('PASS persisted evaluation, retry, conflict and scope isolation')
employee=call(score,dict(b,Fields=dict(account_no='TEST-EMP',segment='EMPLOYEE',other_bank_emi_total=0,other_bank_cc_limit_total=0),RequestId=uid()))
assert len(employee['SourceCalls'])==3 and employee['Decision']=='ELIGIBLE'
missing=call(score,dict(b,Fields={'segment':'PAYROLL'},RequestId=uid()))
assert missing['Decision']=='INCOMPLETE' and missing['Reasons']
print('PASS HRIS segment and incomplete persistence')
samples=call(admin+'/samples')
def simulate(data=samples,config=rules,**options):
    return call(admin+'/simulate',dict(Version=live,Request=dict(b,**options),Rules=config,Responses=data))
bad=copy.deepcopy(samples)
bad['BANK_STATEMENT']['data']['daily'][1]=bad['BANK_STATEMENT']['data']['daily'][0]
assert simulate(bad)['Decision']=='INCOMPLETE'
for salary,ceiling in [(49999,35),(50000,40),(100000,50)]:
    mock=copy.deepcopy(samples)
    mock['CBS']['data'].update(credited=salary,existingJbLoanEmi=int(salary*ceiling/100))
    assert simulate(mock)['Decision']=='DECLINE'
mock=copy.deepcopy(samples)
mock['CBS']['data']['classifiedOverdueFlag']=True
assert simulate(mock)['Decision']=='REFER'
mock['CBS']['data']['kycStatus']='N'
assert simulate(mock)['Decision']=='DECLINE'
cap=copy.deepcopy(rules)
cap['Thresholds'][1]['Minimum']=45
cap['Thresholds'][2]['Minimum']=20
capped=simulate(config=cap,RequestedAmount=50000)
assert capped['Approved']==20000 and capped['Eligible']==20000 and len(capped['SourceCalls'])==2
assert len([x for x in capped['Findings'] if not x['Passed']])>=2
assert len({f['Value'] for f in capped['Facts'] if f['FactCode']=='proposed_emi'})>1
assert any(t['Assessed']==20000 and t['Decision']=='AUTO_APPROVE' for t in capped['Trials'])
cap['Thresholds'][0]['Minimum']=45
assert simulate(config=cap)['Decision']=='DECLINE'
assert simulate(Fields=dict(fields,other_bank_emi_total=-5))['Decision']=='INCOMPLETE'
call('/credit-score/JBPLC/E_LOAN/'+capped['EvaluationId'],status=404)
print('PASS isolated simulations, daily series validation, salary gates, referral, multiple caps and re-scoring')
broken=copy.deepcopy(rules)
broken['Calculations'][1]['Formula']='UNKNOWN(credited)'
call(admin+'/validate',broken,status=422)
v=max(x['Version'] for x in call(admin+'/history'))+1
draft=dict(Version=v,Rules=rules)
call(admin+'/drafts',draft,user=2,status=403)
stamp=call(admin+'/drafts',draft)['Stamp']
draft['Stamp']=stamp
new=call(admin+'/drafts/'+str(v),draft,'PUT')['Stamp']
call(admin+'/drafts/'+str(v),draft,'PUT',status=409)
publish=admin+f'/versions/{v}/publish'
cmd=dict(Stamp=new,ExpectedLive=live)
call(publish,cmd,status=403)
call(publish,cmd,user=1,status=204)
child=call(score,dict(b,Fields={},RequestId=uid(),ParentId=eid,RequestedAmount=22000,TenorMonths=8))
assert child['Ver']==live and child['Approved']==22000 and child['Trials'][0]['Tenor']==8
assert call(score,dict(b,RequestId=uid()))['Ver']==v
print('PASS draft validation, concurrency, publication and pinned assessment after republishing')
revision=max(x['Version'] for x in call(admin+'/history'))+1
source=dict(Api='MOCK',Revision=revision,Endpoint='https://demo.invalid/data',Verb='GET',Auth='Bearer',SecretRef='vault://demo/mock',TokenEndpoint=None,TimeoutMs=5000,Retries=1)
call(admin+'/sources',source,status=204)
assert source in call(admin+'/sources')
call(admin+'/sources',dict(source,Endpoint="http://demo.invalid/data"),status=400)
print("PASS connector registration and rejection of insecure URLs")
