import type { BillingRuleVersion, BillingRuleVersionInput } from '../services/api'

export function fiscalVersionInput(version: BillingRuleVersion, duplicate = false): BillingRuleVersionInput {
  return {
    effectiveFrom: version.effectiveFrom,
    effectiveTo: version.effectiveTo,
    vatRules: version.vatRules.map(rule => copyRule(rule, duplicate)),
    exemptionReasons: version.exemptionReasons.map(rule => copyRule(rule, duplicate)),
    withholdingRules: version.withholdingRules.map(rule => copyRule(rule, duplicate)),
  }
}

function copyRule<T extends { id?: string }>(rule: T, duplicate: boolean): T {
  const copy = { ...rule }
  if (duplicate) delete copy.id
  return copy
}

export function removeNewFiscalRule<T extends { id?: string }>(rules: T[], index: number): T[] {
  return rules.filter((rule, position) => position !== index || Boolean(rule.id))
}
