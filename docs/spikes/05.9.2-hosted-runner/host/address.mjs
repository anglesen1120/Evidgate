// Which addresses a hosted job may be connected to: public unicast only, both families.
import net from 'node:net';

const refused4 = new net.BlockList();
for (const [address, prefix] of [
  ['0.0.0.0', 8],
  ['10.0.0.0', 8],
  ['100.64.0.0', 10],
  ['127.0.0.0', 8],
  // A public address that answers with platform services on one cloud.
  ['168.63.129.16', 32],
  ['169.254.0.0', 16],
  ['172.16.0.0', 12],
  ['192.0.0.0', 24],
  ['192.0.2.0', 24],
  ['192.88.99.0', 24],
  ['192.168.0.0', 16],
  ['198.18.0.0', 15],
  ['198.51.100.0', 24],
  ['203.0.113.0', 24],
  ['224.0.0.0', 4],
  ['240.0.0.0', 4],
]) {
  refused4.addSubnet(address, prefix, 'ipv4');
}

// IPv6 is an allow list: global unicast minus its special-purpose blocks. Everything outside
// 2000::/3 (loopback, mapped, NAT64, link-local, unique-local, multicast) is refused by that.
const global6 = new net.BlockList();
global6.addSubnet('2000::', 3, 'ipv6');
const special6 = new net.BlockList();
for (const [address, prefix] of [
  ['2001::', 23],
  ['2001:db8::', 32],
  ['2002::', 16],
  ['3fff::', 20],
]) {
  special6.addSubnet(address, prefix, 'ipv6');
}

export function isPublicAddress(address) {
  if (net.isIPv4(address)) return !refused4.check(address, 'ipv4');
  if (net.isIPv6(address))
    return global6.check(address, 'ipv6') && !special6.check(address, 'ipv6');
  return false;
}
