#!/usr/bin/env bash
set -euo pipefail
# Proves that every stmt/*.sql is the product statement, character for character apart from whitespace: it re-reads
# the cited source range (and the interpolated fragments), strips the C# string syntax and compares the two. A statement
# that changed after this harness was written fails here instead of being measured under its old text. No database needed.
# usage: scripts/load/reads/check-statements.sh      (exit 0: all match; 1: a mismatch or a stale line range)

HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
export ROOT

exec perl -e '
use strict; use warnings;
my $root = $ENV{ROOT}; my $bad = 0; my $n = 0;

sub lines {
  my ($path, $from, $to) = @_;
  open my $h, "<", "$root/$path" or die "cannot read $path: $!";
  my @l = <$h>; close $h; chomp @l;
  die "$path has no line $to" if $to > @l;
  return @l[$from - 1 .. $to - 1];
}

# The SQL text of a C# string constant over those lines, whitespace collapsed.
sub text {
  my @l = @_;
  return $1 if @l == 1 && $l[0] =~ /=\s*"(.*)";\s*$/;
  shift @l if $l[0] =~ /"""\s*$/;
  pop @l if $l[-1] =~ /^\s*""";\s*$/;
  return join(" ", map { s/^\s+|\s+$//gr } grep { /\S/ } @l);
}

for my $file (sort glob("$ARGV[0]/stmt/*.sql")) {
  $n++;
  open my $h, "<", $file or die; my @all = <$h>; close $h; chomp @all;
  my (%frag, $source, $params, @body);
  for (@all) {
    if (/^-- source: (.+):(\d+)-(\d+)$/) { $source = [$1, $2, $3]; }
    elsif (/^-- fragment: (\w+)=(.+):(\d+)-(\d+)$/) { $frag{$1} = [$2, $3, $4]; }
    elsif (/^-- params: ?(.*)$/) { $params = $1; }
    else { push @body, $_; }
  }
  my $name = $file =~ s{.*/}{}r;
  if (!$source) { print "FAIL $name: no -- source line\n"; $bad++; next; }
  my $want = text(lines(@$source));
  for my $k (keys %frag) { my $f = text(lines(@{$frag{$k}})); $want =~ s/\{\Q$k\E\}/$f/g; }
  $want =~ s/\s+/ /g; $want =~ s/^ | $//g;
  my $have = join(" ", @body); $have =~ s/\s+/ /g; $have =~ s/^ | $//g;
  if ($want ne $have) { print "FAIL $name: text differs from $source->[0]:$source->[1]-$source->[2]\n"; $bad++; next; }
  my %used = map { $_ => 1 } ($have =~ /\@([a-z_]+)/g);
  my %declared = map { (split /:/)[0] => 1 } split / /, ($params // "");
  my @missing = grep { !$declared{$_} } sort keys %used; my @extra = grep { !$used{$_} } sort keys %declared;
  if (@missing || @extra) { print "FAIL $name: params differ (undeclared: @missing; unused: @extra)\n"; $bad++; next; }
  print "ok   $name  ($source->[0]:$source->[1]-$source->[2])\n";
}
print "$n statements checked, $bad failed\n";
exit($bad ? 1 : 0);
' "$HERE"
