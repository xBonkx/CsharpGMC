"""Fixed H one-command admission, reviewed literal source only. No generic authority."""
from pathlib import Path
import run_reviewed as machine
from reviewed_backend import BackendPins, NativeDriverPin, ReviewedBackend

H_ADMISSION = machine.Admission(
    Path('D:\\GMC-S01-Dot-Cache-20261226\\dev-index-3012-integration'),
    Path('D:\\GMC-S01-Dot-Cache-20261226\\forge-triple-onecommand-fixture-3112h\\forge-lab-manifest.json'),
    Path('D:\\GMC-S01-Dot-Cache-20261226\\forge-triple-onecommand-fixture-3112h\\forge-run-6bf06d605efa40ffa0112bc18044d405'),
    Path('D:\\GMC-S01-Dot-Cache-20261226\\forge-triple-onecommand-fixture-3112h\\forge-launcher-preflight-H-12eba2ca'),
    '5659a8479f479a83e6d163062a9484d73f5f1edc',
    ('c5a2525c-d010-44f2-a44e-f88e56423ae7', '698ef19c7d644ab990cc108105db287d', '74a46f63-051d-4992-a6e2-af248cfc8bd0'),
    '8cab2439e0a36c298ceb7db8a2cc5ca8f71b0177f17a794f324bdfea780eef6f',
    'fc0025d53963ba34fd5bb6a5b35d99f2a6081e7cd91b3d9b4154249b84b1536d',
    'b91f4252a394f18dc2c1d5db5cdd5221eb6a550c805015399954c43dc70f1e43',
    '6f2874609c71e2164a0c9941564dc779c3bc6a3ba446820af421ff023c7e0606',
    '772fbd1af08cff45166eaced04697de69dd951e7f2c27dea2ca1d238809a0ded',
    'dee8df8eadce635aeea6b82a0c00100e3bb26ab31ee5873b28d19a7a3cf68030',
    'aee741927905fd013d2617edc9495ec2cba7dff7590477cb95ef8dc47b4c3ed9',
    'd2257e8e5f87c82168fdf744fe52f329e5c96bc8f85ef7d2d9ccc6c6b5a94dd1',
    'baffc8a067a12bc7e107320ae586723184da282f7b4bf381bd50b5f18a4378fd',
    'f3afc08264e4866d841a57144801badf376eaa84c9ccdb8a7d7f04a0ea9eab68',
    False,
    'natural-twin-three',
    '324ff013d501bf9f09875b85630b1b9400760f3101029e6707ec330289d5a46c'
)
H_BACKEND = BackendPins(H_ADMISSION,'h-role.ps1','9785001b0dcf755eddb8af294a373c0b87b2498660f724e76c4d53f9c217c7a3','badf4752413cb0cbdc03fb95820ca167f0cdc63b597ccdb5ef43111180e088b0',
    NativeDriverPin('h-j0-driver.ps1','0f6b1972510daa445943c532ae062e8298c4c87fa393c4a34176acdf22c3c7c8','native-twin-installed-j0-proof.sql','aee741927905fd013d2617edc9495ec2cba7dff7590477cb95ef8dc47b4c3ed9','h-live-j0-proof.log'),
    NativeDriverPin('h-terminal-driver.ps1','9a867e2d3afc66158ae6d8feb15b924cb78503d90d9d40c236615245d83db0c1','native-twin-terminal-j6-proof.template.sql','d2257e8e5f87c82168fdf744fe52f329e5c96bc8f85ef7d2d9ccc6c6b5a94dd1','native-terminal-proof.log'))

def h_factory():
    machine.need(H_BACKEND.digest()==H_ADMISSION.backend_pin_sha,"H_BACKEND_PIN_MISMATCH")
    return ReviewedBackend(H_BACKEND)

def main(argv=None):
    machine.need(not machine.LIVE_ADMISSIONS and not machine.LIVE_ADAPTER_FACTORIES,"H_REGISTRY_ALREADY_POPULATED")
    machine.LIVE_ADMISSIONS=(H_ADMISSION,)
    machine.LIVE_ADAPTER_FACTORIES={H_ADMISSION.approval_sha:h_factory}
    return machine.main(argv)

if __name__=="__main__":
    raise SystemExit(main())
