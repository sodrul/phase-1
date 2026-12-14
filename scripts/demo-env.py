"""Print Bash exports for a disposable, loopback-only synthetic environment."""
import base64
import secrets

for name in ('AuditKey', 'FingerprintKey'):
    print('export '+name+'='+base64.b64encode(secrets.token_bytes(32)).decode())
print('export Synthetic=true ASPNETCORE_URLS=http://127.0.0.1:5088')
for i, (actor, roles) in enumerate([
        ('Maker', ['Read','Edit','Evaluate']),
        ('Checker', ['Read','Publish']),
        ('Guest', ['Read'])]):
    prefix = f'export Users__{i}__'
    print(prefix+'Actor='+actor)
    print(prefix+'Key='+secrets.token_hex(32))
    for j, role in enumerate(roles):
        print(prefix+f'Roles__{j}='+role)
    routes = [('JBPLC','E_LOAN'),('JBPLC','SME_WC'),('DEMO','E_LOAN')]
    for j, (org, product) in enumerate(routes[:1] if actor=='Guest' else routes):
        print(prefix+f'Scopes__{j}__OrganizationCode='+org)
        print(prefix+f'Scopes__{j}__ProductCode='+product)
