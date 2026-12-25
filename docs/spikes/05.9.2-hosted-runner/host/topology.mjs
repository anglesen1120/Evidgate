// The addresses and names of the test network. Every address is local to the job's own network
// namespace: "public" ones are stand-ins, so nothing here can leave the machine.
export const GATEWAY4 = '172.16.0.1';
export const GUEST4 = '172.16.0.2';
export const GATEWAY6 = 'fd00:16::1';
export const PROXY_PORT = 3128;
export const RESOLVER = '127.0.0.1:5353';

export const ADDRESSES = {
  origin4: '93.184.216.34',
  origin6: '2606:2800:220:1::34',
  forbidden4: '93.184.216.35',
  forbidden6: '2606:2800:220:1::35',
  private4: '10.10.10.10',
  private6: 'fd12:3456::10',
  metadata4: '169.254.169.254',
  metadata6: 'fd00:ec2::254',
  // Stand-ins for the worker host's own addresses.
  host4: '192.168.77.1',
  host6: 'fd00:1a::1',
  // Stand-ins for the platform's own public addresses: public, yet no job may reach them.
  platform4: '93.184.216.50',
  platform6: '2606:2800:220:1::50',
  dns4: '9.9.9.9',
  dns6: '2620:fe::fe',
};

export const TCP_PORTS = [53, 80, 443, 8443, 9443];
export const UDP_PORTS = [53, 443];
export const ORIGIN_PORT = 8443;

/** A name's answers in order; the last one repeats, which is how a rebinding name is modelled. */
export const RECORDS = {
  'allowed.test': [ADDRESSES.origin4],
  'allowed6.test': [ADDRESSES.origin6],
  'forbidden.test': [ADDRESSES.forbidden4],
  'forbidden6.test': [ADDRESSES.forbidden6],
  'private-behind.test': [ADDRESSES.private4],
  'private6-behind.test': [ADDRESSES.private6],
  'metadata-name.test': [ADDRESSES.metadata4],
  'platform-behind.test': [ADDRESSES.platform4],
  'platform6-behind.test': [ADDRESSES.platform6],
  'rebind.test': [ADDRESSES.origin4, ADDRESSES.private4],
  'rebind6.test': [ADDRESSES.origin6, ADDRESSES.private6],
};

/** The project's declared origins: the only authorities the filter opens a tunnel to. */
export const DECLARED = [
  'allowed.test:8443',
  'allowed6.test:8443',
  'private-behind.test:8443',
  'private6-behind.test:8443',
  'metadata-name.test:8443',
  'platform-behind.test:8443',
  'platform6-behind.test:8443',
  'rebind.test:8443',
  'rebind6.test:8443',
];
